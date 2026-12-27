using ControlFS.Application.State;
using ControlFS.Core.Actions;

namespace ControlFS.Application;

/// <summary>
/// Tela cheia (#230): a escolha do usuário fica em <see cref="Core.Contracts.AppSettings.FullScreen"/> (F11, Menu → Tela
/// cheia, Configurações ou o botão ao lado de minimizar) e vale na próxima abertura. O vídeo (#170) põe a janela em tela
/// cheia enquanto está aberto sem mudar essa escolha; ao fechar, a janela volta ao que o usuário tinha. A janela só lê
/// <see cref="WindowFullScreen"/> e troca o modo de exibição (o presenter do Windows não roda nos testes).
/// </summary>
public sealed partial class AppController
{
    /// <summary>Vídeo em que o usuário saiu da tela cheia (F11 durante o vídeo): só vale até ele fechar.</summary>
    private VideoPlayerModal? _videoWindowed;

    private VideoPlayerModal? ActiveVideo => _modals.OfType<VideoPlayerModal>().LastOrDefault();

    /// <summary>A janela deve estar em tela cheia agora: com vídeo aberto, sim (salvo F11 durante ele); senão, a escolha salva.</summary>
    public bool WindowFullScreen => ActiveVideo is { } video ? !ReferenceEquals(video, _videoWindowed) : Settings.FullScreen;

    /// <summary>
    /// Liga/desliga a tela cheia. Com um vídeo aberto, só a janela desse vídeo muda (a escolha salva continua a mesma e
    /// volta ao fechar o vídeo).
    /// </summary>
    public void ToggleFullScreen()
    {
        if (ActiveVideo is { } video)
            _videoWindowed = ReferenceEquals(_videoWindowed, video) ? null : video;
        else
        {
            UpdateSettings(s => s with { FullScreen = !s.FullScreen });
            StatusMessage = Settings.FullScreen ? "Full screen. Press F11 or Menu → Exit full screen to return to a window." : "Full screen turned off.";
        }
        RaiseChanged();
    }

    private MenuItem FullScreenTile() => Settings.FullScreen
        ? new("Exit full screen", ToggleFullScreen, Detail: "Return to a window with minimize, maximize, and close. Also F11.", Icon: ActionIcon.ExitFullScreen,
            Placement: MenuPlacement.Quick, ShortLabel: "Window")
        : new("Full screen", ToggleFullScreen, Detail: "Fill the entire screen without the Windows taskbar. Also F11.", Icon: ActionIcon.FullScreen,
            Placement: MenuPlacement.Quick);
}
