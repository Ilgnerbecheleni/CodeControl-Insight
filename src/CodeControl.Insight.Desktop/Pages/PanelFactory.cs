using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Desktop.Pages.Panels;
using CodeControl.Insight.Domain.Alarms;
using CodeControl.Insight.Domain.Devices;
using CodeControl.Insight.Domain.Security;
using Microsoft.Extensions.DependencyInjection;

namespace CodeControl.Insight.Desktop.Pages;

/// <summary>Cria os painéis laterais combinando os serviços registrados com o item escolhido na tela.</summary>
public sealed class PanelFactory(IServiceProvider services)
{
    public BoardPanel AddDevice() => ActivatorUtilities.CreateInstance<BoardPanel>(services, new BoardTarget(null));
    public BoardPanel PairBoard(Device device) => ActivatorUtilities.CreateInstance<BoardPanel>(services, new BoardTarget(device));
    public DevicePanel EditDevice(Device device) => ActivatorUtilities.CreateInstance<DevicePanel>(services, device);

    public PanelViewModel ConfigureVariable(Device device, Variable variable) => variable.Kind == ChannelKind.Analog
        ? ActivatorUtilities.CreateInstance<AnalogPanel>(services, device, variable)
        : ActivatorUtilities.CreateInstance<DigitalPanel>(services, device, variable);

    public VariableDetailsPanel Details(Device device, Variable variable) => ActivatorUtilities.CreateInstance<VariableDetailsPanel>(services, device, variable);
    public AlarmRulePanel AlarmRule(AlarmRule? rule, Action saved) => ActivatorUtilities.CreateInstance<AlarmRulePanel>(services, new AlarmRuleTarget(rule, saved));
    public UserPanel EditUser(User? user, Action saved) => ActivatorUtilities.CreateInstance<UserPanel>(services, new UserTarget(user, saved));
}
