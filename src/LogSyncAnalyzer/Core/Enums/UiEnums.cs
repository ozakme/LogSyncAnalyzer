namespace LogSyncAnalyzer.Core.Enums
{
    /// <summary>
    /// TC2/TC4: UI ayarlarını magic string yerine enum/constant üzerinden tutmak için.
    /// Ayarlar dosyasında string olarak serialize edilmeye devam eder ama kod içinde
    /// bu enum/const değerleri kullanılır.
    /// </summary>
    public enum AppTheme
    {
        Dark,
        Light
    }

    public enum DetailPanelPosition
    {
        Right,
        Bottom
    }

    public enum SyntaxMode
    {
        Auto,
        Xml,
        Json,
        None
    }

    /// <summary>
    /// JSON kaydında kullanılan string sabitleri. Profile/Settings dosyaları eski
    /// kullanıcılarla uyumlu kalsın diye string kalıyor; ama bu sabitler üzerinden
    /// yazılıyor.
    /// </summary>
    public static class SettingKeys
    {
        public static class Theme
        {
            public const string Dark = "Dark";
            public const string Light = "Light";
        }

        public static class Position
        {
            public const string Right = "Right";
            public const string Bottom = "Bottom";
        }

        public static class Syntax
        {
            public const string Auto = "Auto";
            public const string Xml = "XML";
            public const string Json = "JSON";
            public const string None = "None";
        }

        public static class Profile
        {
            public const string Default = "Varsayilan";
            public const string Analyze = "Analiz Modu";
            public const string Light = "Aydinlik";
        }
    }
}
