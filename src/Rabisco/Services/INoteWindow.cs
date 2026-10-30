using Rabisco.Models;

namespace Rabisco.Services;

/// <summary>Janela de um cartão (nota de texto ou calendário) controlada pelo <see cref="NoteManager"/>.</summary>
public interface INoteWindow
{
    Note Note { get; }

    void BringToFront();

    void FlushPendingChanges();

    void Close();
}
