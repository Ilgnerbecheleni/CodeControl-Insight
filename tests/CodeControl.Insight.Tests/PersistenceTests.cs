using CodeControl.Insight.Persistence.Local;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Devices;
using CodeControl.Insight.Application.History;
using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Dashboards;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Alarms;
using CodeControl.Insight.Domain.Devices;
using CodeControl.Insight.Domain.History;
using CodeControl.Insight.Domain.Security;

namespace CodeControl.Insight.Tests;

public class PersistenceTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private static HistoryBatch Samples(int variable, int count, DateTime start, TimeSpan step) =>
        new() { Analog = [.. Enumerable.Range(0, count).Select(i => new AnalogSample(variable, start + step * i, start + step * i, 12, i, DataQuality.Good))] };

    [Fact]
    public async Task Regravar_o_mesmo_lote_nao_duplica()
    {
        await using var app = await TestHost.StartAsync();
        var store = app.Get<IHistoryStore>();
        var batch = Samples(1, 50, Now.AddHours(-1), TimeSpan.FromSeconds(1));
        await store.WriteAsync([batch, batch], HistoryDestination.LocalOnly, default);
        await store.WriteAsync([batch], HistoryDestination.LocalOnly, default);
        Assert.Equal(50, (await app.Get<IDatabaseMaintenance>().GetInfoAsync(default)).Records);
    }

    [Fact]
    public async Task Paginas_vem_do_mais_recente_e_respeitam_o_filtro()
    {
        await using var app = await TestHost.StartAsync();
        await app.Get<IHistoryStore>().WriteAsync([Samples(1, 30, Now.AddHours(-1), TimeSpan.FromSeconds(1)),
            new() { Analog = [new(1, Now, Now, 0, -25, DataQuality.UnderRange)] }], HistoryDestination.LocalOnly, default);
        var reader = app.Get<IHistoryReader>();
        var page = await reader.ReadAnalogPageAsync(1, Now.AddDays(-1), Now, QualityFilter.GoodOnly, 10, 10, default);
        Assert.Equal(Enumerable.Range(10, 10).Select(i => (double?)i).Reverse(), page.Select(p => p.Value));
        Assert.Single(await reader.ReadAnalogPageAsync(1, Now.AddDays(-1), Now, QualityFilter.ProblemsOnly, 0, 10, default));
    }

    [Fact]
    public async Task Retencao_por_dias_e_por_quantidade()
    {
        await using var app = await TestHost.StartAsync();
        var store = app.Get<IHistoryStore>();
        await store.WriteAsync([Samples(1, 100, Now.AddDays(-20), TimeSpan.FromHours(1)), Samples(2, 100, Now.AddDays(-5), TimeSpan.FromHours(1)), Samples(3, 10, Now.AddHours(-2), TimeSpan.FromMinutes(1))], HistoryDestination.LocalOnly, default);
        var configuration = app.Get<ConfigurationService>();
        var maintenance = app.Get<IDatabaseMaintenance>();
        await configuration.SaveRetentionAsync(new RetentionSettings { RetentionDays = 10 });
        Assert.Equal(100, await maintenance.CleanupAsync(default));
        await app.Get<ISettingsStore>().SaveAsync(new RetentionSettings { RetentionDays = 10, MaxRecords = 20 });
        await maintenance.CleanupAsync(default);
        Assert.InRange((await maintenance.GetInfoAsync(default)).Records, 10, 20);
    }

    [Fact]
    public async Task Backup_e_restauracao_devolvem_os_cadastros()
    {
        var folder = Directory.CreateTempSubdirectory("insight-tests-").FullName;
        await using (var app = await TestHost.StartAsync(folder))
        {
            var service = app.Get<DeviceService>();
            var first = await service.CreateAsync("Original", "Sala");
            var backups = app.Get<IBackupService>();
            var file = await backups.CreateAsync(backups.DefaultFolder, default);
            Assert.Equal(file.Path, Assert.Single(backups.List(backups.DefaultFolder)).Path);
            await service.DeleteAsync(first.Id);
            await service.CreateAsync("Posterior", "Sala");

            var fake = Path.Combine(folder, "foto.db");
            await File.WriteAllTextAsync(fake, "não é um banco");
            await Assert.ThrowsAsync<DomainException>(() => backups.ScheduleRestoreAsync(fake, default));
            await backups.ScheduleRestoreAsync(file.Path, default);
        }
        await using (var app = await TestHost.StartAsync(folder))
        {
            Assert.Equal("Original", Assert.Single(await app.Get<DeviceService>().ListAsync()).Name);
            Assert.NotEmpty(Directory.GetFiles(folder, "*.antes-da-restauracao-*"));
        }
        Directory.Delete(folder, true);
    }

    [Fact]
    public async Task Copia_antes_de_atualizar_a_estrutura_e_um_banco_integro()
    {
        await using var app = await TestHost.StartAsync();
        await app.Get<DeviceService>().CreateAsync("Preservado", "Sala");
        var copy = await app.Get<LocalDatabase>().CopyBeforeUpgradeAsync(default);
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={copy}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Name FROM Devices";
        Assert.Equal("Preservado", await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task Excluir_dispositivo_remove_historico_e_alarmes()
    {
        await using var app = await TestHost.StartAsync();
        var service = app.Get<DeviceService>();
        var device = await service.CreateAsync("A", "B");
        device = (await service.ListAsync()).Single();
        var variable = device.Variables[0];
        await app.Get<IHistoryStore>().WriteAsync([Samples(variable.Id, 5, Now, TimeSpan.FromSeconds(1))], HistoryDestination.LocalOnly, default);
        await service.ConfigureAsync(device.Id, variable.Id, "Nível", true, new AnalogSettings { ScaleMin = 0, ScaleMax = 100, LowLimit = 10, HighLimit = 90 });
        var alarms = app.Get<IAlarmRepository>();
        Assert.Equal([AlarmType.AboveLimit, AlarmType.BelowLimit], (await alarms.ListRulesAsync()).Select(r => r.Type).Order());
        await service.ConfigureAsync(device.Id, variable.Id, "Nível", true, new AnalogSettings { ScaleMin = 0, ScaleMax = 100, HighLimit = 80 });
        Assert.Equal(80, Assert.Single(await alarms.ListRulesAsync()).Threshold);

        await service.DeleteAsync(device.Id);
        Assert.Empty(await alarms.ListRulesAsync());
        Assert.Equal(0, (await app.Get<IDatabaseMaintenance>().GetInfoAsync(default)).Records);
    }

    [Fact]
    public async Task Perfis_limitam_as_operacoes_no_caso_de_uso()
    {
        await using var app = await TestHost.StartAsync();
        var users = app.Get<UserService>();
        await users.SaveAsync(null, "Operador", "operador", UserRole.Operator, true, "senha-forte-2");
        await Assert.ThrowsAsync<ValidationException>(() => users.SaveAsync(null, "Outro", "OPERADOR", UserRole.Viewer, true, "senha-forte-2"));
        var admin = (await users.ListAsync()).Single(u => u.UserName == "admin");
        await Assert.ThrowsAsync<DomainException>(() => users.SaveAsync(admin, "Administrador", "admin", UserRole.Viewer, true, null));

        var session = app.Get<SessionService>();
        await session.LoginAsync("Operador", "senha-forte-2");
        await Assert.ThrowsAsync<DomainException>(() => app.Get<DeviceService>().CreateAsync("X", "Y"));
        await Assert.ThrowsAsync<DomainException>(() => users.CreateFirstAdministratorAsync("X", "novo", "senha-forte-3"));
        for (var i = 0; i < 5; i++) await Assert.ThrowsAsync<DomainException>(() => session.LoginAsync("admin", "errada"));
        Assert.Contains("Aguarde", (await Assert.ThrowsAsync<DomainException>(() => session.LoginAsync("admin", "senha-forte-1"))).Message);
        Assert.Contains(await app.Get<IAuditLog>().ListAsync(50), a => a.Action == "Usuário criado");
    }

    [Fact]
    public async Task Senhas_nao_ficam_em_texto_puro()
    {
        await using var app = await TestHost.StartAsync();
        var user = (await app.Get<UserService>().ListAsync()).Single();
        Assert.StartsWith("pbkdf2-sha512$", user.PasswordHash);
        Assert.DoesNotContain("senha-forte-1", user.PasswordHash);
    }

    [Fact]
    public async Task Relatorios_sao_gerados_nos_tres_formatos()
    {
        await using var app = await TestHost.StartAsync();
        var device = await app.AddPairedAsync("CC-AQ-0001", d =>
        {
            d.Variables[0].Configure("=Temperatura", true, new AnalogSettings { Quantity = "Temperatura", Unit = "°C", ScaleMin = 0, ScaleMax = 100 });
            d.Variables[4].Configure("Peças", true, new DigitalSettings { Mode = DigitalMode.Counter, Factor = 2 });
        });
        var (temperature, parts) = (device.Variables[0], device.Variables[4]);
        var hour = new DateTime(Now.Year, Now.Month, Now.Day, 0, 0, 0, DateTimeKind.Utc);
        await app.Get<IHistoryStore>().WriteAsync([Samples(temperature.Id, 100, hour, TimeSpan.FromSeconds(1)), new()
        {
            Periods = [new(parts.Id, hour) { Pulses = 10 }, new(parts.Id, hour.AddMinutes(15)) { Pulses = 5 }, new(parts.Id, hour.AddHours(1)) { Pulses = 1 }]
        }], HistoryDestination.LocalOnly, default);

        var reports = app.Get<ReportService>();
        ReportSource[] sources = [new(device, temperature), new(device, parts)];
        foreach (var (format, extension) in new[] { (ExportFormat.Csv, "csv"), (ExportFormat.Excel, "xlsx"), (ExportFormat.Pdf, "pdf") })
            foreach (var kind in new[] { ReportKind.Records, ReportKind.Temperature, ReportKind.Counting, ReportKind.Production })
            {
                var path = Path.Combine(app.Folder, $"{kind}.{extension}");
                await reports.ExportAsync(kind, sources, hour, hour.AddDays(1), QualityFilter.All, format, path, null);
                Assert.True(new FileInfo(path).Length > 100);
                Assert.False(File.Exists(path + ".parcial"));
            }

        var csv = await File.ReadAllLinesAsync(Path.Combine(app.Folder, "Records.csv"));
        Assert.Equal(1 + 100 + 3, csv.Length);
        Assert.Contains(";'=Temperatura;", csv[1]);
        var counting = await File.ReadAllLinesAsync(Path.Combine(app.Folder, "Counting.csv"));
        Assert.Equal(3, counting.Length);
        Assert.Contains(";30;un;15", counting[1]);
        await Assert.ThrowsAsync<DomainException>(() => reports.ExportAsync(ReportKind.Operation, sources, hour, hour.AddDays(1), QualityFilter.All, ExportFormat.Csv, "x.csv", null));
    }
}

public class DashboardTests
{
    private static Widget W(int x, int y, int w, int h, WidgetType type = WidgetType.NumericValue) => new(Guid.NewGuid(), type, x, y, w, h, new WidgetOptions());

    [Fact]
    public void Mover_empurra_os_vizinhos_e_nunca_sobrepoe()
    {
        Widget[] widgets = [W(0, 0, 6, 4), W(6, 0, 6, 4), W(0, 4, 6, 4)];
        var result = GridLayout.Place(widgets, widgets[1] with { X = 2, Y = 1 });
        Assert.All(result, a => Assert.DoesNotContain(result, a.Overlaps));
        Assert.Equal(widgets.Select(w => w.Id), result.Select(w => w.Id));
        Assert.Equal((2, 1), (result[1].X, result[1].Y));
    }

    [Fact]
    public void Tamanho_e_posicao_respeitam_a_grade()
    {
        var widget = GridLayout.Clamp(W(30, -4, 1, 1));
        Assert.Equal((20, 0, 4, 3), (widget.X, widget.Y, widget.Width, widget.Height));
        Assert.Equal((12, 0), GridLayout.FindSpace([W(0, 0, 12, 4)], 12, 4));
    }

    [Fact]
    public void Desfazer_e_refazer()
    {
        var history = new UndoHistory<int>(1);
        history.Push(2);
        history.Push(3);
        Assert.Equal(2, history.Undo());
        Assert.Equal(3, history.Redo());
        history.Undo();
        history.Push(9);
        Assert.False(history.CanRedo);
    }

    [Fact]
    public void Componentes_aceitam_somente_variaveis_compativeis()
    {
        var device = Device.Create("A", "B", DateTime.UtcNow);
        Assert.True(WidgetCatalog.Get(WidgetType.Tank).IsCompatible(device.Variables[0]));
        Assert.False(WidgetCatalog.Get(WidgetType.Tank).IsCompatible(device.Variables[4]));
        Assert.True(WidgetCatalog.Get(WidgetType.DigitalState).IsCompatible(device.Variables[4]));
        Assert.Equal(Enum.GetValues<WidgetType>().Order(), WidgetCatalog.Items.Select(i => i.Type).Order());
    }

    [Fact]
    public async Task Ciclo_completo_com_exportacao_e_importacao()
    {
        await using var app = await TestHost.StartAsync();
        var device = await app.AddPairedAsync("CC-AQ-0001");
        var service = app.Get<DashboardService>();
        foreach (var template in DashboardTemplates.Items)
        {
            var widgets = template.Build(template.Suggest(device.Variables));
            Assert.All(widgets, a => Assert.DoesNotContain(widgets, a.Overlaps));
            await service.CreateAsync(template.Name, widgets);
        }
        var all = await service.ListAsync();
        Assert.Single(all, d => d.IsHome);
        var generic = all.Single(d => d.Name == "Dashboard genérico");
        await service.SetHomeAsync(generic);
        var (imported, missing) = await service.ImportAsync(await service.ExportAsync(generic));
        Assert.Equal(0, missing);
        Assert.Equal(generic.Widgets.Select(w => (w.Type, w.X, w.Y, w.Options)), imported.Widgets.Select(w => (w.Type, w.X, w.Y, w.Options)));
        await service.DuplicateAsync(generic);
        await service.DeleteAsync(imported);
        Assert.Equal(generic.Id, (await service.ListAsync()).Single(d => d.IsHome).Id);
        await Assert.ThrowsAsync<DomainException>(() => service.ImportAsync("{}"));
    }
}
