using System.Reflection;
using ControlFS.Application.State;
using ControlFS.Core.Actions;

namespace ControlFS.Application;

public sealed partial class AppController
{
    public const string SourceUrl = "https://github.com/nextestudios/ControlFS";

    /// <summary>Versão em execução (a mesma que o atualizador usa).</summary>
    public string AppVersion =>
        _updates?.CurrentVersion.ToString()
        ?? (Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "?");

    internal void ShowAbout()
    {
        var channel = Settings.IncludePrereleases ?? (_updates?.CurrentVersion.IsPrerelease ?? true) ? "includes prereleases" : "stable only";
        PushModal(new AboutModal(AppVersion,
        [
            ("Version", AppVersion),
            ("Updates", _updates is null ? "unavailable in this build" : $"{(_updates.IsInstalled ? "automatic (installed version)" : "manual (portable version)")} · {channel}"),
            ("License", "GNU Affero General Public License v3.0 only (AGPL-3.0-only)"),
            ("Source code", SourceUrl),
            ("Third-party notices", "THIRD_PARTY_NOTICES.md, in the source code and installation folder"),
            ("Privacy", "no login, no telemetry; everything stays on your computer"),
        ]));
    }

    private void HandleAbout(AboutModal modal, InputAction action)
    {
        if (action is InputAction.Back or InputAction.Confirm or InputAction.OpenAppMenu) CloseModal(modal);
    }
}
