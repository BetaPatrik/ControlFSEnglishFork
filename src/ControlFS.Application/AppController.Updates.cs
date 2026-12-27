using ControlFS.Application.State;
using ControlFS.Core.Actions;
using ControlFS.Core.Contracts;
using ControlFS.Core.Models;

namespace ControlFS.Application;

public enum UpdateState
{
    Idle,
    Checking,
    Downloading,
    /// <summary>Instalador baixado e verificado, aguardando o usuário (ou a saída do app).</summary>
    Ready,
    /// <summary>Nova versão encontrada no modo portátil: atualização manual.</summary>
    AvailableManual,
    UpToDate,
    Failed,
}

public sealed partial class AppController
{
    /// <summary>
    /// Falso em CI e quando o app é aberto por um script de teste (o app de verdade liga na janela): a atualização
    /// automática fecharia o app no meio do smoke. Os testes deixam ligado.
    /// </summary>
    public bool AllowAutoInstall { get; init; } = true;

    /// <summary>Alguma ação do usuário já chegou desde a abertura: a atualização automática não reinicia mais o app por cima dele.</summary>
    private bool _userActedSinceStart;
    private readonly IUpdateService? _updates;
    private bool _installerLaunched;

    public UpdateState UpdateState { get; private set; }
    public UpdateManifest? AvailableUpdate { get; private set; }
    public ReadyUpdate? ReadyUpdate { get; private set; }
    public string? UpdateMessage { get; private set; }
    public ReleaseVersion? CurrentVersion => _updates?.CurrentVersion;

    /// <summary>Relógio injetável para testes.</summary>
    internal Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;

    private bool IncludePrereleases => Settings.IncludePrereleases ?? _updates?.CurrentVersion.IsPrerelease ?? false;

    private string UpdateMenuLabel => UpdateState switch
    {
        UpdateState.Ready => $"Update {ReadyUpdate!.Manifest.Version} ready",
        UpdateState.Downloading => "Updates (downloading…)",
        UpdateState.Checking => "Updates (checking…)",
        _ => "Updates",
    };

    /// <summary>
    /// A verificação automática espera <see cref="OnFirstFrame"/> (o app de verdade chama depois de desenhar a janela):
    /// preparar a conexão HTTPS não disputa a thread de UI com a abertura. Os testes deixam desligado.
    /// </summary>
    public bool DeferUpdateCheckToFirstFrame { get; init; }

    private bool _firstFrameSeen;
    private bool _updateCheckAfterFirstFrame;

    /// <summary>Janela desenhada pela primeira vez: começa o trabalho adiável da inicialização.</summary>
    public void OnFirstFrame()
    {
        _firstFrameSeen = true;
        if (!_updateCheckAfterFirstFrame) return;
        _updateCheckAfterFirstFrame = false;
        StartAutomaticUpdateCheck();
    }

    private void StartAutomaticUpdateCheck()
    {
        if (DeferUpdateCheckToFirstFrame && !_firstFrameSeen)
        {
            _updateCheckAfterFirstFrame = true;
            return;
        }
        if (_updates is null || !Settings.AutoCheckUpdates) return;
        Track(CheckForUpdatesAsync(manual: false));
    }

    public Task CheckForUpdatesNowAsync() => CheckForUpdatesAsync(manual: true);

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_updates is null || UpdateState is UpdateState.Checking or UpdateState.Downloading or UpdateState.Ready) return;
        UpdateState = UpdateState.Checking;
        UpdateMessage = null;
        RaiseChanged();
        var result = await _updates.CheckAsync(IncludePrereleases, CancellationToken.None);
        UpdateSettings(s => s with { LastUpdateCheck = Now() });
        switch (result.Outcome)
        {
            case UpdateCheckOutcome.UpToDate:
                UpdateState = UpdateState.UpToDate;
                if (manual) ShowMessage("Updates", [("Current version", _updates.CurrentVersion.ToString())], "You are already on the latest version.", icon: ActionIcon.Success);
                break;
            case UpdateCheckOutcome.Failed:
                UpdateState = UpdateState.Failed;
                UpdateMessage = result.Message;
                if (manual) ShowMessage("Could not check for updates", [("Reason", result.Message ?? "unknown")], icon: ActionIcon.Error);
                break;
            case UpdateCheckOutcome.UpdateAvailable:
                AvailableUpdate = result.Manifest;
                if (_updates.IsInstalled) await DownloadUpdateAsync(result.Manifest!, manual);
                else
                {
                    UpdateState = UpdateState.AvailableManual;
                    if (manual || TopModal is null)
                        ShowMessage($"New version {result.Manifest!.Version}", [("Current version", _updates.CurrentVersion.ToString()), ("Page", result.Manifest.ReleasePageUrl)],
                            "In portable mode, updates are manual: download the new package from the release page. With the installer, ControlFS updates automatically.", icon: ActionIcon.Update);
                }
                break;
        }
        RaiseChanged();
    }

    private async Task DownloadUpdateAsync(UpdateManifest manifest, bool manual)
    {
        UpdateState = UpdateState.Downloading;
        RaiseChanged();
        try
        {
            ReadyUpdate = await _updates!.DownloadAsync(manifest, null, CancellationToken.None);
            UpdateState = UpdateState.Ready;
            if (!manual && CanInstallAutomatically() && Settings.LastAutoInstallAttempt != manifest.Version.ToString())
            {
                UpdateSettings(s => s with { LastAutoInstallAttempt = manifest.Version.ToString() });
                // Logo depois de abrir, sem nada em andamento e sem o usuário ter começado a usar: instala e reabre já na versão nova.
                StatusMessage = $"Updating to {manifest.Version}…";
                InstallUpdateNow();
                if (_installerLaunched) return;
            }
            // Não interrompe o usuário no meio de um diálogo ou de uma operação de disco.
            if (manual || (TopModal is null && Operations.ActiveCount == 0)) ShowUpdateReady();
            else StatusMessage = $"Update {manifest.Version} ready. Open the menu to install.";
        }
        catch (UpdateException ex)
        {
            UpdateState = UpdateState.Failed;
            UpdateMessage = ex.Message;
            if (manual) ShowMessage("Failed to download update", [("Reason", ex.Message)], icon: ActionIcon.Error);
        }
        catch (IOException ex)
        {
            UpdateState = UpdateState.Failed;
            UpdateMessage = "Could not write the update to disk.";
            if (manual) ShowError("Failed to download update", [], ex, "Download update");
        }
    }

    /// <summary>
    /// A atualização automática da abertura só vale para o app instalado, com a opção ligada, nas primeiras ações depois de abrir:
    /// nenhuma operação, nenhuma janela aberta e nenhuma tecla ou botão ainda. Se o usuário já começou a usar, fica o aviso de sempre.
    /// </summary>
    private bool CanInstallAutomatically() =>
        AllowAutoInstall && Settings.AutoInstallUpdates && _updates is { IsInstalled: true } && !_installerLaunched
        && !_userActedSinceStart && Operations.ActiveCount == 0 && TopModal is null;

    private void ShowUpdateReady()
    {
        if (ReadyUpdate is not { } ready) return;
        var dialog = new DialogModal($"Update {ready.Manifest.Version} ready",
        [
            ("Current version", _updates!.CurrentVersion.ToString()),
            ("New version", ready.Manifest.Version + (ready.Manifest.Version.IsPrerelease ? " (prerelease)" : string.Empty)),
            ("Verification", "manifest signature and SHA-256 verified"),
            ("Notes", ready.Manifest.ReleasePageUrl),
        ])
        { Message = Operations.ActiveCount > 0 ? "Operations are in progress: installation will wait until they finish." : null, Icon = ActionIcon.Update };
        var later = new DialogOption(Settings.InstallUpdatesOnExit ? "Later (install on exit)" : "Later", DialogOptionKind.Safe, () => CloseModal(dialog), icon: ActionIcon.Close);
        dialog.Options.Add(new DialogOption("Install and restart", DialogOptionKind.Primary, () =>
        {
            CloseModal(dialog);
            InstallUpdateNow();
        }, icon: ActionIcon.Update));
        dialog.Options.Add(later);
        dialog.BackOption = later;
        PushModal(dialog);
    }

    private void InstallUpdateNow()
    {
        if (ReadyUpdate is not { } ready || _updates is null) return;
        if (Operations.ActiveCount > 0)
        {
            ShowMessage("Wait for operations", [("In progress", Operations.ActiveCount.ToString())], "The update will be offered again when the operations finish.", icon: ActionIcon.Warning);
            return;
        }
        try
        {
            _updates.LaunchInstaller(ready, relaunchAfterInstall: true);
            _installerLaunched = true;
            RequestExit();
        }
        catch (Exception ex) when (ex is UpdateException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            ShowError("Could not install update", [], ex, "Install update");
        }
    }

    /// <summary>
    /// Chamado pela janela ao fechar. Com "instalar ao sair" ligado, inicia o instalador verificado em modo silencioso
    /// (sem reabrir o app). Nunca durante operações de disco.
    /// </summary>
    public void PrepareShutdown()
    {
        if (_installerLaunched || _updates is null || ReadyUpdate is not { } ready || !Settings.InstallUpdatesOnExit || !_updates.IsInstalled) return;
        if (Operations.ActiveCount > 0) return;
        try
        {
            _updates.LaunchInstaller(ready, relaunchAfterInstall: false);
            _installerLaunched = true;
        }
        catch (Exception ex) when (ex is UpdateException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            // Na saída não há como avisar; a atualização continua disponível na próxima abertura.
        }
    }

    private void RequestExit() => ExitRequested?.Invoke();

    private void ShowUpdatesMenu()
    {
        if (_updates is null) return;
        var busy = UpdateState is UpdateState.Checking or UpdateState.Downloading;
        var items = new List<MenuItem>();
        if (ReadyUpdate is { } ready)
            items.Add(new MenuItem($"Install {ready.Manifest.Version} and restart", InstallUpdateNow,
                Operations.ActiveCount > 0 ? "Wait for running operations to finish." : null, Icon: ActionIcon.Update));
        items.Add(new MenuItem("Check now", () => Track(CheckForUpdatesNowAsync()),
            busy ? "Already checking or downloading." : ReadyUpdate is not null ? "An update is already ready." : null,
            Detail: $"Current version {_updates.CurrentVersion}" + (Settings.LastUpdateCheck is { } last ? $" · last checked {last.LocalDateTime:g}" : string.Empty), Icon: ActionIcon.Refresh));
        items.Add(new MenuItem($"Check automatically: {(Settings.AutoCheckUpdates ? "yes" : "no")}",
            () => UpdateSettings(s => s with { AutoCheckUpdates = !s.AutoCheckUpdates }),
            Detail: "One check against GitHub releases each time the app starts; no personal data is sent.", Icon: ActionIcon.Operations));
        items.Add(new MenuItem($"Auto-update on launch: {(Settings.AutoInstallUpdates ? "yes" : "no")}",
            () => UpdateSettings(s => s with { AutoInstallUpdates = !s.AutoInstallUpdates }),
            _updates.IsInstalled ? null : "Installed version only; the portable version is updated manually.",
            Detail: "On launch, if a new verified version is available, ControlFS installs and restarts automatically, as long as you haven't started using it and nothing is running.", Icon: ActionIcon.Update));
        items.Add(new MenuItem($"Install on exit: {(Settings.InstallUpdatesOnExit ? "yes" : "no")}",
            () => UpdateSettings(s => s with { InstallUpdatesOnExit = !s.InstallUpdatesOnExit }),
            _updates.IsInstalled ? null : "Installed version only; the portable version is updated manually.", Icon: ActionIcon.Exit));
        items.Add(new MenuItem($"Prerelease versions: {(Settings.IncludePrereleases is null ? $"auto ({(IncludePrereleases ? "yes" : "no")})" : Settings.IncludePrereleases.Value ? "yes" : "no")}",
            () => UpdateSettings(s => s with { IncludePrereleases = s.IncludePrereleases switch { null => true, true => false, false => null } }), Icon: ActionIcon.Labels));
        if (UpdateMessage is { } message) items.Add(new MenuItem("Last error: " + message, null, message, Icon: ActionIcon.Error));
        PushModal(new MenuModal("Updates", items) { Icon = ActionIcon.Update });
    }
}
