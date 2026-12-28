namespace NeoPlugins.BadgesPlus;

public enum BadgeSource
{
    Opexgram = 0,
    ExteraGram = 1,
    ExDesktop = 2,
    VibeGram = 3,
    AstraGram = 4,
    PixelGram = 5,
    VisualGram = 6,
    Cherrygram = 7,
}

public sealed record BadgeInfo(
    long Id,
    long DocumentId,
    string Caption,
    BadgeSource Source,
    string Role = "",
    int Tier = 1,
    int Flags = 0,
    string Title = "",
    string Icon = "",
    string ColorHex = "",
    string Color2Hex = "",
    string BadgeKey = "");
