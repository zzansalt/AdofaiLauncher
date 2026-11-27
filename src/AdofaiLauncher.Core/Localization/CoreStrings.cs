namespace AdofaiLauncher.Core.Localization;

public static class CoreStrings
{
    public static string CurrentLanguage { get; set; } = "en";

    public static bool IsKorean =>
        string.Equals(CurrentLanguage, "ko", StringComparison.OrdinalIgnoreCase);

    public static string T(string en, string ko) => IsKorean ? ko : en;
}
