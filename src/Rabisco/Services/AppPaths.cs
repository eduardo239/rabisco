namespace Rabisco.Services;

/// <summary>Pasta onde ficam os dados do usuário (banco, chave do cofre, configurações e imagens).</summary>
public static class AppPaths
{
    public static string DataFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Rabisco");
}
