namespace Rabisco.Services;

/// <summary>
/// Guarda uma cópia da imagem de cada cartão de imagem em %LocalAppData%\Rabisco\images, para o cartão
/// continuar funcionando se o arquivo original for movido ou apagado. A nota guarda só o nome do arquivo.
/// </summary>
public static class ImageStore
{
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".ico"];

    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Rabisco",
        "images");

    public static string PathFor(string fileName) => Path.Combine(Folder, Path.GetFileName(fileName));

    public static bool Exists(string fileName) => fileName.Length > 0 && File.Exists(PathFor(fileName));

    /// <summary>Copia a imagem escolhida para a pasta do app e devolve o nome do arquivo guardado.</summary>
    public static string Import(string sourcePath)
    {
        Directory.CreateDirectory(Folder);
        var fileName = Guid.NewGuid().ToString("N") + Path.GetExtension(sourcePath).ToLowerInvariant();
        File.Copy(sourcePath, PathFor(fileName), overwrite: false);
        return fileName;
    }

    public static void Delete(string fileName)
    {
        if (fileName.Length == 0)
        {
            return;
        }

        try
        {
            File.Delete(PathFor(fileName));
        }
        catch (IOException)
        {
            // Arquivo em uso ou já removido: não vale travar a exclusão do cartão.
        }
    }
}
