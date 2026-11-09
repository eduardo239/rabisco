using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Rabisco.Interop;
using Rabisco.Models;
using Rabisco.Services;
using Rabisco.Theming;
using Windows.Graphics;
using WinRT.Interop;

namespace Rabisco;

/// <summary>Elementos da barra superior e do menu que todo cartão tem; o <see cref="CardFrame"/> cuida do comportamento.</summary>
public sealed record CardParts(
    Grid Root,
    Grid DragRegion,
    ColumnDefinition CaptionInset,
    Button PinButton,
    FontIcon PinIcon,
    Flyout MoreFlyout,
    Button ShowListButton,
    Button DeleteButton,
    FrameworkElement DeleteConfirmPanel,
    Button CancelDeleteButton,
    Button ConfirmDeleteButton);

/// <summary>
/// Comportamento comum dos cartões novos (imagem, timer, relógio, contador): barra de título sobreposta,
/// posição e tamanho salvos, fixar no topo, tema e o fluxo de excluir. A janela só cuida do próprio conteúdo.
/// </summary>
public sealed class CardFrame
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(400);

    private readonly Window _window;
    private readonly Note _note;
    private readonly NoteManager _manager;
    private readonly CardParts _parts;
    private readonly nint _hwnd;
    private readonly int _defaultWidth;
    private readonly int _defaultHeight;
    private readonly DispatcherQueueTimer _layoutTimer;
    private readonly Action? _onThemeApplied;
    private bool _layoutDirty;

    public CardFrame(
        Window window,
        Note note,
        NoteManager manager,
        CardParts parts,
        int defaultWidth,
        int defaultHeight,
        bool resizable = true,
        Action? onThemeApplied = null)
    {
        _window = window;
        _note = note;
        _manager = manager;
        _parts = parts;
        _defaultWidth = defaultWidth;
        _defaultHeight = defaultHeight;
        _onThemeApplied = onThemeApplied;

        WindowTheme.Attach(window, parts.Root, ApplyTheme);

        window.ExtendsContentIntoTitleBar = true;
        window.SetTitleBar(parts.DragRegion);

        _hwnd = WindowNative.GetWindowHandle(window);
        window.AppWindow.IsShownInSwitchers = false;
        if (window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsResizable = resizable;
            presenter.IsAlwaysOnTop = note.IsPinned;
        }

        RestoreBounds();

        _layoutTimer = window.DispatcherQueue.CreateTimer();
        _layoutTimer.Interval = SaveDelay;
        _layoutTimer.IsRepeating = false;
        _layoutTimer.Tick += (_, _) => FlushLayout();

        UpdatePinButton();
        parts.PinButton.Click += (_, _) => TogglePin();
        parts.MoreFlyout.Opening += (_, _) => ResetDeletePanel();
        parts.ShowListButton.Click += (_, _) =>
        {
            parts.MoreFlyout.Hide();
            App.Current.ShowMainWindow();
        };
        parts.DeleteButton.Click += (_, _) => RequestDelete();
        parts.CancelDeleteButton.Click += (_, _) => ResetDeletePanel();
        parts.ConfirmDeleteButton.Click += (_, _) =>
        {
            parts.MoreFlyout.Hide();
            _manager.Delete(_note);
        };

        parts.Root.Loaded += (_, _) =>
        {
            ApplyTheme();
            UpdateCaptionInset();
        };
        parts.Root.ActualThemeChanged += (_, _) => ApplyTheme();
        window.AppWindow.Changed += OnAppWindowChanged;
    }

    public void BringToFront()
    {
        _window.AppWindow.Show();
        _window.Activate();
        NativeMethods.SetForegroundWindow(_hwnd);
    }

    /// <summary>Chamado no Closed da janela: salva a posição e para de ouvir o AppWindow.</summary>
    public void Close()
    {
        _window.AppWindow.Changed -= OnAppWindowChanged;
        FlushLayout();
    }

    public void FlushLayout()
    {
        _layoutTimer.Stop();
        if (!_layoutDirty)
        {
            return;
        }

        _layoutDirty = false;
        _manager.SaveLayout(_note);
    }

    // ---- Posição e tamanho ----

    private void RestoreBounds()
    {
        var scale = NativeMethods.GetDpiForWindow(_hwnd) / 96.0;
        var width = _note.Width > 0 ? _note.Width : (int)(_defaultWidth * scale);
        var height = _note.Height > 0 ? _note.Height : (int)(_defaultHeight * scale);

        // Janela de tamanho fixo ignora tamanhos salvos de quando era redimensionável.
        if (_window.AppWindow.Presenter is OverlappedPresenter { IsResizable: false })
        {
            width = (int)(_defaultWidth * scale);
            height = (int)(_defaultHeight * scale);
        }

        if (_note.X is int x && _note.Y is int y)
        {
            var bounds = new RectInt32(x, y, width, height);
            // Ignora a posição salva se o monitor onde o cartão estava não existe mais.
            if (DisplayArea.GetFromRect(bounds, DisplayAreaFallback.None) is not null)
            {
                _window.AppWindow.MoveAndResize(bounds);
                return;
            }
        }

        _window.AppWindow.Resize(new SizeInt32(width, height));
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidSizeChange)
        {
            UpdateCaptionInset();
        }

        if (!args.DidPositionChange && !args.DidSizeChange)
        {
            return;
        }

        _note.X = sender.Position.X;
        _note.Y = sender.Position.Y;
        _note.Width = sender.Size.Width;
        _note.Height = sender.Size.Height;
        _layoutDirty = true;
        _layoutTimer.Stop();
        _layoutTimer.Start();
    }

    // Reserva espaço para o botão fechar desenhado pelo sistema.
    private void UpdateCaptionInset()
    {
        if (_parts.Root.XamlRoot is { } root)
        {
            _parts.CaptionInset.Width = new GridLength(_window.AppWindow.TitleBar.RightInset / root.RasterizationScale);
        }
    }

    // ---- Tema, fixar e excluir ----

    private void ApplyTheme()
    {
        _parts.Root.Background = new SolidColorBrush(ThemePalette.Background);
        TitleBarColors.Apply(_window.AppWindow.TitleBar, _parts.Root.ActualTheme == ElementTheme.Dark);
        _onThemeApplied?.Invoke();
    }

    private void TogglePin()
    {
        _note.IsPinned = !_note.IsPinned;
        if (_window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = _note.IsPinned;
        }

        UpdatePinButton();
        _manager.SaveLayout(_note);
    }

    private void UpdatePinButton()
    {
        _parts.PinIcon.Glyph = _note.IsPinned ? "" : "";
        AutomationProperties.SetName(_parts.PinButton, _note.IsPinned ? "Desafixar do topo" : "Fixar sempre no topo");
    }

    private void RequestDelete()
    {
        if (_note.IsEmpty)
        {
            _parts.MoreFlyout.Hide();
            _manager.Delete(_note);
            return;
        }

        _parts.DeleteButton.Visibility = Visibility.Collapsed;
        _parts.DeleteConfirmPanel.Visibility = Visibility.Visible;
    }

    private void ResetDeletePanel()
    {
        _parts.DeleteButton.Visibility = Visibility.Visible;
        _parts.DeleteConfirmPanel.Visibility = Visibility.Collapsed;
    }
}
