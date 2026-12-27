using System.Globalization;
using ControlFS.Application.State;
using ControlFS.Core.Actions;
using ControlFS.Core.Contracts;
using ControlFS.Core.Input;

namespace ControlFS.Application;

/// <summary>
/// Menu → Controle ativo (#80): escolher explicitamente o controle que comanda a UI e avisar quando um remapeador
/// (Steam Input, DS4Windows) expõe o controle físico e uma cópia virtual ao mesmo tempo. A escolha vale para a sessão.
/// </summary>
public sealed partial class AppController
{
    private readonly HashSet<string> _duplicateNoticeShown = new(StringComparer.Ordinal);
    private bool _activeLocked;

    /// <summary>Rótulo do item no menu principal.</summary>
    private string ActiveControllerMenuLabel =>
        _diagnostics is { IsActiveDeviceLocked: true } d && d.Devices.FirstOrDefault(x => x.SessionKey == d.ActiveDeviceKey) is { } active
            ? $"Active controller: {active.Name}…"
            : "Active controller: automatic…";

    internal void ShowActiveControllerMenu()
    {
        if (_diagnostics is not { } diagnostics) return;
        var connected = diagnostics.Devices.ToList();
        var duplicates = ControllerDuplicates.Find(connected);
        var items = new List<MenuItem>
        {
            new("Automatic" + (diagnostics.IsActiveDeviceLocked ? string.Empty : " (current)"), () => SelectActiveController(null),
                Detail: "Any controller takes over when a button is pressed (except on sensitive confirmations).", Icon: ActionIcon.Operations),
        };
        var focus = 0;
        foreach (var device in connected)
        {
            var isActive = string.Equals(device.SessionKey, diagnostics.ActiveDeviceKey, StringComparison.Ordinal);
            if (isActive && diagnostics.IsActiveDeviceLocked) focus = items.Count;
            var canDrive = device.IsGamepad || ProfileFor(device) is not null;
            items.Add(new MenuItem(device.Name + (isActive ? (diagnostics.IsActiveDeviceLocked ? " (chosen)" : " (in use)") : string.Empty),
                () => SelectActiveController(device),
                canDrive ? null : "Joystick without a profile: configure it in Menu → Unmapped controllers first.",
                Detail: DescribeForMenu(device, connected, duplicates), Icon: ActionIcon.Controller));
        }
        if (connected.Count == 0)
            items.Add(new MenuItem("No controller connected", null, "Connect a controller; the keyboard continues to work.", Icon: ActionIcon.Controller));
        PushModal(new MenuModal("Active controller", items) { Icon = ActionIcon.Controller, FocusIndex = focus });
    }

    private void SelectActiveController(InputDeviceInfo? device)
    {
        if (_diagnostics is null) return;
        _diagnostics.SelectActiveDevice(device?.SessionKey);
        _activeLocked = _diagnostics.IsActiveDeviceLocked;
        if (device is not null && !string.Equals(_diagnostics.ActiveDeviceKey, device.SessionKey, StringComparison.Ordinal))
        {
            SetStatus("The chosen controller was disconnected.");
            return;
        }
        if (device is not null) SetActiveController(device.IsGamepad ? device.Family : ControllerFamily.Generic);
        SetStatus(device is null
            ? "Active controller automatic: any controller takes over when a button is pressed."
            : $"Active controller: {device.Name}. Only it controls ControlFS until you switch back to automatic.");
    }

    /// <summary>A camada de entrada avisa quando um controle conecta ou desconecta.</summary>
    public void OnControllersChanged()
    {
        if (_diagnostics is null) return;
        if (_activeLocked && !_diagnostics.IsActiveDeviceLocked)
        {
            _activeLocked = false;
            SetStatus("The chosen controller was disconnected; any controller can take over again.");
            return;
        }
        if (_diagnostics.IsActiveDeviceLocked) return; // já escolheu: sem aviso
        foreach (var duplicate in ControllerDuplicates.Find(_diagnostics.Devices.ToList()))
        {
            if (!_duplicateNoticeShown.Add(duplicate.Virtual.SessionKey)) continue;
            SetStatus($"\"{duplicate.Virtual.Name}\" looks like a virtual copy ({SourceName(duplicate.Source)}) of another controller: "
                + "each button may trigger twice. Choose one in Menu → Active controller.");
            return;
        }
    }

    private static string DescribeForMenu(InputDeviceInfo device, IReadOnlyCollection<InputDeviceInfo> connected, IReadOnlyList<ControllerDuplicate> duplicates)
    {
        var parts = new List<string>
        {
            device.IsGamepad ? $"{FamilyName(device.Family)} · {device.TypeName}" : "raw joystick",
            string.Create(CultureInfo.InvariantCulture, $"VID:PID {device.VendorId:X4}:{device.ProductId:X4}"),
        };
        var source = ControllerDuplicates.SourceOf(device, connected);
        parts.Add(source == VirtualSource.None ? "physical" : $"virtual ({SourceName(source)})");
        var detail = string.Join(" · ", parts);
        if (duplicates.FirstOrDefault(d => ReferenceEquals(d.Virtual, device)) is { } duplicate)
            detail += $". May duplicate {string.Join(", ", duplicate.Others.Select(o => $"\"{o.Name}\""))}: choose only one.";
        return detail;
    }

    internal static string SourceName(VirtualSource source) => source switch
    {
        VirtualSource.Sdl => "SDL",
        VirtualSource.SteamInput => "Steam Input",
        VirtualSource.LikelyEmulatedXbox360 => "likely DS4Windows/ViGEm",
        _ => "physical",
    };
}
