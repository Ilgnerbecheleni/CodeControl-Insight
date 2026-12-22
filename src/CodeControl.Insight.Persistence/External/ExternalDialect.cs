using System.Data;
using System.Data.Common;
using System.Net.Sockets;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Settings;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using Npgsql;

namespace CodeControl.Insight.Persistence.External;

/// <summary>Coluna de uma tabela externa. <c>Type</c> é o tipo lógico, traduzido por cada banco.</summary>
internal sealed record ExternalColumn(string Name, DbType Type, bool Nullable = false, int Length = 0);

internal sealed record ExternalTable(string Name, IReadOnlyList<ExternalColumn> Columns, int KeyColumns, bool Update)
{
    /// <summary>Tabelas do histórico. A instalação faz parte da chave, então vários computadores podem usar o mesmo banco.</summary>
    public static readonly ExternalTable Variables = new("insight_variables",
    [
        new("installation_id", DbType.String, Length: 36), new("variable_id", DbType.Int32), new("device_name", DbType.String, Length: 80),
        new("device_location", DbType.String, Length: 80), new("hardware_id", DbType.String, true, 64), new("channel", DbType.String, Length: 16),
        new("name", DbType.String, Length: 80), new("variable_type", DbType.String, Length: 16), new("unit", DbType.String, Length: 16),
        new("factor", DbType.Double)
    ], 2, true);

    public static readonly ExternalTable Analog = new("insight_analog_samples",
    [
        new("installation_id", DbType.String, Length: 36), new("variable_id", DbType.Int32), new("source_ms", DbType.Int64), new("received_ms", DbType.Int64),
        new("source_utc", DbType.DateTime), new("raw_value", DbType.Double, true), new("value", DbType.Double, true), new("quality", DbType.Int32)
    ], 3, false);

    public static readonly ExternalTable Digital = new("insight_digital_events",
    [
        new("installation_id", DbType.String, Length: 36), new("variable_id", DbType.Int32), new("source_ms", DbType.Int64), new("received_ms", DbType.Int64),
        new("source_utc", DbType.DateTime), new("state", DbType.Int32, true), new("quality", DbType.Int32)
    ], 3, false);

    public static readonly ExternalTable Periods = new("insight_period_totals",
    [
        new("installation_id", DbType.String, Length: 36), new("variable_id", DbType.Int32), new("bucket_ms", DbType.Int64), new("bucket_utc", DbType.DateTime),
        new("pulses", DbType.Int64), new("run_seconds", DbType.Double), new("off_seconds", DbType.Double), new("starts", DbType.Int64)
    ], 3, true);

    public static readonly IReadOnlyList<ExternalTable> All = [Variables, Analog, Digital, Periods];

    public IEnumerable<string> Keys => Columns.Take(KeyColumns).Select(c => c.Name);
    public IEnumerable<string> Values => Columns.Skip(KeyColumns).Select(c => c.Name);
}

/// <summary>Diferenças entre os bancos suportados: conexão, tipos, gravação idempotente e paginação.</summary>
internal abstract class ExternalDialect
{
    public static ExternalDialect For(ExternalDatabaseKind kind) => kind switch
    {
        ExternalDatabaseKind.MySql => new MySqlDialect(),
        ExternalDatabaseKind.PostgreSql => new PostgreSqlDialect(),
        _ => new SqlServerDialect()
    };

    public abstract DbConnection Create(ExternalDatabaseSettings settings, string password);
    protected abstract string TypeName(ExternalColumn column);
    protected abstract string CurrentSchema { get; }

    /// <summary>Grava somente o que falta. Repetir o mesmo lote depois de uma queda não duplica registros.</summary>
    public abstract string UpsertSql(ExternalTable table, IEnumerable<string> rows);
    public virtual string Page(string skip, string take) => $"LIMIT {take} OFFSET {skip}";
    protected abstract (string Message, string? Hint)? Explain(Exception exception);

    public string ExistsSql => $"SELECT table_name FROM information_schema.tables WHERE table_schema = {CurrentSchema} AND table_name LIKE 'insight%'";

    public string CreateSql(ExternalTable table) =>
        $"CREATE TABLE {table.Name} ({string.Join(", ", table.Columns.Select(c => $"{c.Name} {TypeName(c)} {(c.Nullable ? "NULL" : "NOT NULL")}"))}, PRIMARY KEY ({string.Join(", ", table.Keys)}))";

    public ConnectionTestResult Translate(Exception exception)
    {
        if (Explain(exception) is { } known) return new(false, known.Message, known.Hint);
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain })
                return new(false, "O servidor não foi encontrado.", "Confira o nome digitado ou use o endereço IP.");
            if (e is SocketException) return new(false, "O servidor não respondeu nesta porta.", "Verifique se o banco está ligado, a porta e o firewall.");
            if (e is System.Security.Authentication.AuthenticationException)
                return new(false, "A conexão criptografada foi recusada: o certificado do servidor não é confiável.", "Instale um certificado válido ou, em rede confiável, marque a opção de aceitar o certificado.");
        }
        return exception is TimeoutException or OperationCanceledException
            ? new(false, "O tempo de conexão se esgotou.", "Verifique o endereço, a porta e o firewall.")
            : new(false, exception.Message);
    }

    protected static readonly (string, string?) BadLogin = ("Usuário ou senha recusados pelo banco.", null);
    protected static readonly (string, string?) NoDatabase = ("O banco informado não existe ou este usuário não tem acesso a ele.", "Crie o banco no servidor e libere o acesso antes de testar.");

    private sealed class SqlServerDialect : ExternalDialect
    {
        public override DbConnection Create(ExternalDatabaseSettings s, string password) => new SqlConnection(new SqlConnectionStringBuilder
        {
            DataSource = $"{s.Server},{s.Port}",
            InitialCatalog = s.Database,
            UserID = s.UserName,
            Password = password,
            Encrypt = s.Encrypt ? SqlConnectionEncryptOption.Mandatory : SqlConnectionEncryptOption.Optional,
            TrustServerCertificate = s.TrustServerCertificate,
            ConnectTimeout = s.TimeoutSeconds,
            ApplicationName = "CodeControl Insight"
        }.ToString());

        protected override string CurrentSchema => "SCHEMA_NAME()";
        public override string Page(string skip, string take) => $"OFFSET {skip} ROWS FETCH NEXT {take} ROWS ONLY";

        protected override string TypeName(ExternalColumn c) => c.Type switch
        {
            DbType.String => $"NVARCHAR({c.Length})",
            DbType.Int32 => "INT",
            DbType.Int64 => "BIGINT",
            DbType.DateTime => "DATETIME2(3)",
            _ => "FLOAT"
        };

        public override string UpsertSql(ExternalTable t, IEnumerable<string> rows)
        {
            var columns = string.Join(", ", t.Columns.Select(c => c.Name));
            var update = t.Update ? $" WHEN MATCHED THEN UPDATE SET {string.Join(", ", t.Values.Select(v => $"{v} = s.{v}"))}" : "";
            return $"MERGE {t.Name} WITH (HOLDLOCK) AS d USING (VALUES {string.Join(", ", rows)}) AS s ({columns}) ON {string.Join(" AND ", t.Keys.Select(k => $"d.{k} = s.{k}"))}"
                + $" WHEN NOT MATCHED THEN INSERT ({columns}) VALUES ({string.Join(", ", t.Columns.Select(c => "s." + c.Name))}){update};";
        }

        protected override (string, string?)? Explain(Exception e) => e is SqlException sql
            ? sql.Number switch
            {
                18456 => BadLogin,
                4060 => NoDatabase,
                229 or 262 => ("O usuário não tem permissão para esta operação no banco.", "Peça ao administrador permissão para criar e gravar tabelas."),
                -2146893019 or -2146893022 => ("O certificado do servidor não é confiável.", "Instale um certificado válido ou, em rede confiável, marque a opção de aceitar o certificado."),
                _ => null
            }
            : null;
    }

    private sealed class MySqlDialect : ExternalDialect
    {
        public override DbConnection Create(ExternalDatabaseSettings s, string password) => new MySqlConnection(new MySqlConnectionStringBuilder
        {
            Server = s.Server,
            Port = (uint)s.Port,
            Database = s.Database,
            UserID = s.UserName,
            Password = password,
            SslMode = !s.Encrypt ? MySqlSslMode.Disabled : s.TrustServerCertificate ? MySqlSslMode.Required : MySqlSslMode.VerifyFull,
            // Sem TLS, o login padrão do MySQL 8 troca a senha cifrada com a chave pública do servidor.
            AllowPublicKeyRetrieval = !s.Encrypt,
            ConnectionTimeout = (uint)s.TimeoutSeconds,
            ApplicationName = "CodeControl Insight"
        }.ToString());

        protected override string CurrentSchema => "DATABASE()";

        protected override string TypeName(ExternalColumn c) => c.Type switch
        {
            DbType.String => $"VARCHAR({c.Length}) CHARACTER SET utf8mb4",
            DbType.Int32 => "INT",
            DbType.Int64 => "BIGINT",
            DbType.DateTime => "DATETIME(3)",
            _ => "DOUBLE"
        };

        public override string UpsertSql(ExternalTable t, IEnumerable<string> rows)
        {
            var update = t.Update ? t.Values.Select(v => $"{v} = VALUES({v})") : t.Keys.Take(1).Select(k => $"{k} = {t.Name}.{k}");
            return $"INSERT INTO {t.Name} ({string.Join(", ", t.Columns.Select(c => c.Name))}) VALUES {string.Join(", ", rows)} ON DUPLICATE KEY UPDATE {string.Join(", ", update)}";
        }

        protected override (string, string?)? Explain(Exception e) => e is MySqlException mysql
            ? mysql.ErrorCode switch
            {
                MySqlErrorCode.AccessDenied => BadLogin,
                MySqlErrorCode.UnknownDatabase or MySqlErrorCode.DatabaseAccessDenied => NoDatabase,
                MySqlErrorCode.TableAccessDenied => ("O usuário não tem permissão para esta operação no banco.", "Peça ao administrador permissão para criar e gravar tabelas."),
                _ => null
            }
            : null;
    }

    private sealed class PostgreSqlDialect : ExternalDialect
    {
        public override DbConnection Create(ExternalDatabaseSettings s, string password) => new NpgsqlConnection(new NpgsqlConnectionStringBuilder
        {
            Host = s.Server,
            Port = s.Port,
            Database = s.Database,
            Username = s.UserName,
            Password = password,
            SslMode = !s.Encrypt ? SslMode.Disable : s.TrustServerCertificate ? SslMode.Require : SslMode.VerifyFull,
            Timeout = s.TimeoutSeconds,
            ApplicationName = "CodeControl Insight"
        }.ToString());

        protected override string CurrentSchema => "CURRENT_SCHEMA()";

        protected override string TypeName(ExternalColumn c) => c.Type switch
        {
            DbType.String => $"VARCHAR({c.Length})",
            DbType.Int32 => "INTEGER",
            DbType.Int64 => "BIGINT",
            DbType.DateTime => "TIMESTAMPTZ",
            _ => "DOUBLE PRECISION"
        };

        public override string UpsertSql(ExternalTable t, IEnumerable<string> rows)
        {
            var action = t.Update ? $"DO UPDATE SET {string.Join(", ", t.Values.Select(v => $"{v} = EXCLUDED.{v}"))}" : "DO NOTHING";
            return $"INSERT INTO {t.Name} ({string.Join(", ", t.Columns.Select(c => c.Name))}) VALUES {string.Join(", ", rows)} ON CONFLICT ({string.Join(", ", t.Keys)}) {action}";
        }

        protected override (string, string?)? Explain(Exception e) => e is PostgresException pg
            ? pg.SqlState switch
            {
                PostgresErrorCodes.InvalidPassword or PostgresErrorCodes.InvalidAuthorizationSpecification => BadLogin,
                PostgresErrorCodes.InvalidCatalogName => NoDatabase,
                PostgresErrorCodes.InsufficientPrivilege => ("O usuário não tem permissão para esta operação no banco.", "Peça ao administrador permissão para criar e gravar tabelas."),
                _ => null
            }
            : null;
    }
}
