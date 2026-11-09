using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rabisco.Interop;
using Rabisco.Models;
using Rabisco.Services;
using Rabisco.Theming;
using Windows.Graphics;
using VirtualKey = Windows.System.VirtualKey;
using WinRT.Interop;

namespace Rabisco;

/// <summary>Cartão de calculadora simples: expressão digitável ou pelo teclado, com + - × ÷ ^ ( ) %.</summary>
public sealed partial class CalculatorWindow : Window, INoteWindow
{
    private const int DefaultWidth = 300;
    private const int DefaultHeight = 380;
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(400);

    // (rótulo, texto inserido, ação especial). Linha a linha, 4 colunas.
    private enum Special { None, Clear, Backspace, Equals }

    private static readonly (string Label, string Text, Special Action)[][] Layout =
    [
        [("C", "", Special.Clear), ("⌫", "", Special.Backspace), ("(", "(", Special.None), (")", ")", Special.None)],
        [("7", "7", Special.None), ("8", "8", Special.None), ("9", "9", Special.None), ("÷", "/", Special.None)],
        [("4", "4", Special.None), ("5", "5", Special.None), ("6", "6", Special.None), ("×", "*", Special.None)],
        [("1", "1", Special.None), ("2", "2", Special.None), ("3", "3", Special.None), ("−", "-", Special.None)],
        [("0", "0", Special.None), (",", ",", Special.None), ("^", "^", Special.None), ("+", "+", Special.None)],
        [("%", "%", Special.None), ("=", "", Special.Equals)],
    ];

    private readonly NoteManager _manager;
    private readonly nint _hwnd;
    private readonly DispatcherQueueTimer _layoutTimer;
    private readonly DispatcherQueueTimer _contentTimer;
    private bool _layoutDirty;
    private bool _contentDirty;

    public CalculatorWindow(Note note, NoteManager manager)
    {
        Note = note;
        _manager = manager;
        InitializeComponent();
        WindowTheme.Attach(this, RootGrid, ApplyColors);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);

        _hwnd = WindowNative.GetWindowHandle(this);
        AppWindow.IsShownInSwitchers = false;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
            presenter.IsAlwaysOnTop = note.IsPinned;
        }

        RestoreBounds();

        _layoutTimer = DispatcherQueue.CreateTimer();
        _layoutTimer.Interval = SaveDelay;
        _layoutTimer.IsRepeating = false;
        _layoutTimer.Tick += (_, _) => FlushLayout();

        _contentTimer = DispatcherQueue.CreateTimer();
        _contentTimer.Interval = SaveDelay;
        _contentTimer.IsRepeating = false;
        _contentTimer.Tick += (_, _) => FlushContent();

        BuildKeypad();
        ExpressionBox.Text = note.Content;
        ExpressionBox.SelectionStart = ExpressionBox.Text.Length;
        UpdatePreview();

        ApplyFont();
        UpdatePinButton();
        AppSettings.FontChanged += OnFontChanged;

        RootGrid.Loaded += (_, _) =>
        {
            ApplyColors();
            UpdateCaptionInset();
            ExpressionBox.Focus(FocusState.Programmatic);
        };
        RootGrid.ActualThemeChanged += (_, _) => ApplyColors();
        AppWindow.Changed += OnAppWindowChanged;
        Closed += OnClosed;
    }

    public Note Note { get; }

    public void BringToFront()
    {
        AppWindow.Show();
        Activate();
        NativeMethods.SetForegroundWindow(_hwnd);
    }

    public void FlushPendingChanges()
    {
        FlushContent();
        FlushLayout();
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        AppSettings.FontChanged -= OnFontChanged;
        FlushPendingChanges();
        _manager.OnWindowClosed(this);
    }

    // ---- Posição e tamanho ----

    private void RestoreBounds()
    {
        var scale = NativeMethods.GetDpiForWindow(_hwnd) / 96.0;
        // Tamanho fixo: ignora tamanhos salvos de quando a calculadora ainda era redimensionável.
        var width = (int)(DefaultWidth * scale);
        var height = (int)(DefaultHeight * scale);

        if (Note.X is int x && Note.Y is int y)
        {
            var bounds = new RectInt32(x, y, width, height);
            // Ignora a posição salva se o monitor onde o cartão estava não existe mais.
            if (DisplayArea.GetFromRect(bounds, DisplayAreaFallback.None) is not null)
            {
                AppWindow.MoveAndResize(bounds);
                return;
            }
        }

        AppWindow.Resize(new SizeInt32(width, height));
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

        Note.X = sender.Position.X;
        Note.Y = sender.Position.Y;
        Note.Width = sender.Size.Width;
        Note.Height = sender.Size.Height;
        _layoutDirty = true;
        _layoutTimer.Stop();
        _layoutTimer.Start();
    }

    private void FlushLayout()
    {
        _layoutTimer.Stop();
        if (!_layoutDirty)
        {
            return;
        }

        _layoutDirty = false;
        _manager.SaveLayout(Note);
    }

    // Reserva espaço para o botão fechar desenhado pelo sistema.
    private void UpdateCaptionInset()
    {
        if (RootGrid.XamlRoot is { } root)
        {
            CaptionInsetColumn.Width = new GridLength(AppWindow.TitleBar.RightInset / root.RasterizationScale);
        }
    }

    // ---- Fonte e cores ----

    private void ApplyFont() => FontScope.FontFamily = NoteFonts.Get(AppSettings.FontKey).Family;

    private void OnFontChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(ApplyFont);

    private void ApplyColors()
    {
        var dark = RootGrid.ActualTheme == ElementTheme.Dark;
        RootGrid.Background = new SolidColorBrush(ThemePalette.Background);
        ResultText.Foreground = new SolidColorBrush(ThemePalette.Ink);
        TitleBarColors.Apply(AppWindow.TitleBar, dark);
    }

    // ---- Teclado e expressão ----

    private void BuildKeypad()
    {
        for (var column = 0; column < 4; column++)
        {
            Keypad.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        for (var row = 0; row < Layout.Length; row++)
        {
            Keypad.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var column = 0;
            foreach (var (label, text, action) in Layout[row])
            {
                var button = new Button
                {
                    Content = label,
                    FontSize = 15,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Style = action == Special.Equals ? (Style)Application.Current.Resources["AccentButtonStyle"] : null,
                };
                AutomationProperties.SetName(button, AccessibleName(label));
                button.Click += (_, _) => Press(text, action);

                Grid.SetRow(button, row);
                Grid.SetColumn(button, column);
                // O "=" ocupa o resto da última linha.
                if (action == Special.Equals)
                {
                    Grid.SetColumnSpan(button, 4 - column);
                }

                Keypad.Children.Add(button);
                column++;
            }
        }
    }

    private static string AccessibleName(string label) => label switch
    {
        "C" => "Limpar",
        "⌫" => "Apagar",
        "÷" => "Dividir",
        "×" => "Multiplicar",
        "−" => "Subtrair",
        "+" => "Somar",
        "^" => "Potência",
        "%" => "Porcentagem",
        "=" => "Calcular",
        "," => "Vírgula",
        "(" => "Abrir parênteses",
        ")" => "Fechar parênteses",
        _ => label,
    };

    private void Press(string text, Special action)
    {
        switch (action)
        {
            case Special.Clear:
                ExpressionBox.Text = string.Empty;
                break;
            case Special.Backspace:
                Backspace();
                break;
            case Special.Equals:
                Commit();
                break;
            default:
                Insert(text);
                break;
        }

        ExpressionBox.Focus(FocusState.Programmatic);
    }

    private void Insert(string text)
    {
        var start = ExpressionBox.SelectionStart;
        ExpressionBox.Text = ExpressionBox.Text.Remove(start, ExpressionBox.SelectionLength).Insert(start, text);
        ExpressionBox.SelectionStart = start + text.Length;
    }

    private void Backspace()
    {
        var start = ExpressionBox.SelectionStart;
        var length = ExpressionBox.SelectionLength;
        if (length == 0)
        {
            if (start == 0)
            {
                return;
            }

            start--;
            length = 1;
        }

        ExpressionBox.Text = ExpressionBox.Text.Remove(start, length);
        ExpressionBox.SelectionStart = start;
    }

    // "=" / Enter: troca a expressão pelo resultado, para continuar a conta a partir dele.
    private void Commit()
    {
        var result = ExpressionEvaluator.Evaluate(ExpressionBox.Text);
        if (result.Value is double value)
        {
            var text = ExpressionEvaluator.Format(value);
            ExpressionBox.Text = text;
            ExpressionBox.SelectionStart = text.Length;
        }
        else if (!string.IsNullOrWhiteSpace(ExpressionBox.Text))
        {
            ShowError(result.Error);
        }
    }

    private void ExpressionBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            Commit();
            e.Handled = true;
        }
    }

    private void ExpressionBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdatePreview();
        Note.Content = ExpressionBox.Text;
        _contentDirty = true;
        _contentTimer.Stop();
        _contentTimer.Start();
    }

    // Resultado ao vivo: some enquanto a expressão ainda está incompleta.
    private void UpdatePreview()
    {
        var result = ExpressionEvaluator.Evaluate(ExpressionBox.Text);
        ResultText.FontSize = 22;
        ResultText.Text = result.Value is double value ? "= " + ExpressionEvaluator.Format(value) : string.Empty;
    }

    private void ShowError(string? message)
    {
        ResultText.FontSize = 12;
        ResultText.Text = message ?? "Expressão inválida";
    }

    private void FlushContent()
    {
        _contentTimer.Stop();
        if (!_contentDirty)
        {
            return;
        }

        _contentDirty = false;
        _manager.SaveContent(Note);
    }

    // ---- Barra superior e menu ----

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        Note.IsPinned = !Note.IsPinned;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = Note.IsPinned;
        }

        UpdatePinButton();
        _manager.SaveLayout(Note);
    }

    private void UpdatePinButton()
    {
        PinIcon.Glyph = Note.IsPinned ? "" : "";
        var label = Note.IsPinned ? "Desafixar do topo" : "Fixar sempre no topo";
        AutomationProperties.SetName(PinButton, label);
    }

    private void MoreFlyout_Opening(object sender, object e)
    {
        DeleteButton.Visibility = Visibility.Visible;
        DeleteConfirmPanel.Visibility = Visibility.Collapsed;
    }

    private void ShowList_Click(object sender, RoutedEventArgs e)
    {
        MoreFlyout.Hide();
        App.Current.ShowMainWindow();
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (Note.IsEmpty)
        {
            MoreFlyout.Hide();
            _manager.Delete(Note);
            return;
        }

        DeleteButton.Visibility = Visibility.Collapsed;
        DeleteConfirmPanel.Visibility = Visibility.Visible;
    }

    private void CancelDelete_Click(object sender, RoutedEventArgs e)
    {
        DeleteButton.Visibility = Visibility.Visible;
        DeleteConfirmPanel.Visibility = Visibility.Collapsed;
    }

    private void ConfirmDelete_Click(object sender, RoutedEventArgs e)
    {
        MoreFlyout.Hide();
        _manager.Delete(Note);
    }
}
