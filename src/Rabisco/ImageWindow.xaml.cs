using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Rabisco.Models;
using Rabisco.Services;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Rabisco;

/// <summary>Cartão que mostra uma imagem escolhida pelo usuário; a imagem acompanha o tamanho da janela.</summary>
public sealed partial class ImageWindow : Window, INoteWindow
{
    private readonly NoteManager _manager;
    private readonly CardFrame _frame;
    private bool _choosing;

    public ImageWindow(Note note, NoteManager manager)
    {
        Note = note;
        _manager = manager;
        InitializeComponent();

        _frame = new CardFrame(
            this, note, manager,
            new CardParts(RootGrid, DragRegion, CaptionInsetColumn, PinButton, PinIcon, MoreFlyout, ShowListButton, DeleteButton, DeleteConfirmPanel, CancelDeleteButton, ConfirmDeleteButton),
            defaultWidth: 360,
            defaultHeight: 300);

        MoreFlyout.Opening += (_, _) => NameBox.Text = Data.Name;
        MoreFlyout.Closed += (_, _) => CommitName();
        ShowImage();

        // Cartão novo, ainda sem imagem: já abre o seletor de arquivos.
        RootGrid.Loaded += async (_, _) =>
        {
            if (Note.Content.Length == 0)
            {
                await ChooseAsync();
            }
        };
        Closed += OnClosed;
    }

    public Note Note { get; }

    private ImageCardData Data => ImageCardData.Parse(Note.Content);

    public void BringToFront() => _frame.BringToFront();

    public void FlushPendingChanges() => _frame.FlushLayout();

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _frame.Close();
        _manager.OnWindowClosed(this);
    }

    private void ShowImage()
    {
        TitleText.Text = Data.Name;
        if (ImageStore.Exists(Data.File))
        {
            Picture.Source = new BitmapImage(new Uri(ImageStore.PathFor(Data.File)));
            EmptyState.Visibility = Visibility.Collapsed;
        }
        else
        {
            Picture.Source = null;
            EmptyState.Visibility = Visibility.Visible;
        }
    }

    private void NameBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            CommitName();
            MoreFlyout.Hide();
            e.Handled = true;
        }
    }

    private void NameBox_LostFocus(object sender, RoutedEventArgs e) => CommitName();

    // Guarda o nome digitado (ao dar Enter, sair do campo ou fechar o menu).
    private void CommitName()
    {
        var name = NameBox.Text.Trim();
        if (name.Length > ImageCardData.MaxNameLength)
        {
            name = name[..ImageCardData.MaxNameLength];
        }

        var data = Data;
        if (data.Name == name)
        {
            return;
        }

        Note.Content = (data with { Name = name }).Serialize();
        _manager.SaveContent(Note);
        TitleText.Text = name;
    }

    private async void Choose_Click(object sender, RoutedEventArgs e)
    {
        MoreFlyout.Hide();
        await ChooseAsync();
    }

    private async Task ChooseAsync()
    {
        if (_choosing)
        {
            return;
        }

        _choosing = true;
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                ViewMode = PickerViewMode.Thumbnail,
            };
            foreach (var extension in ImageStore.Extensions)
            {
                picker.FileTypeFilter.Add(extension);
            }

            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            string stored;
            try
            {
                stored = ImageStore.Import(file.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            var previous = Data.File;
            Note.Content = (Data with { File = stored }).Serialize();
            _manager.SaveContent(Note);
            ShowImage();
            ImageStore.Delete(previous);
        }
        finally
        {
            _choosing = false;
        }
    }
}
