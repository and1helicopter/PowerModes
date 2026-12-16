namespace PowerModes.Core;

public static class GameLibrary
{
    // Executable hints only. Never assume an installation directory or launch anything.
    public static AppRule[] Create() =>
    [
        Integrated("Hades", "Hades.exe"),
        Integrated("Hollow Knight", "hollow_knight.exe"),
        Integrated("Stardew Valley", "Stardew Valley.exe"),
        Integrated("Dome Keeper", "domekeeper.exe"),
        Integrated("Thronefall", "Thronefall.exe"),
        Integrated("Eastward", "Eastward.exe"),
        Integrated("Sea of Stars", "SeaOfStars.exe"),
        Integrated("Dave the Diver", "DaveTheDiver.exe"),
        Integrated("Citizen Sleeper 2", "Citizen Sleeper 2.exe"),
        Integrated("Shape of Dreams", "Shape of Dreams.exe"),
        Integrated("Vampire Crawlers", "VampireCrawlers.exe"),
        Integrated("Tomb Raider I-III Remastered", "tomb123.exe"),
        Integrated("The Artful Escape", "ArtfulEscape-Win64-Shipping.exe"),
        Integrated("Comrade Secrets Escape", "Comrade Secrets Escape.exe"),
        Integrated("Pathfinder: Kingmaker", "Kingmaker.exe"),
        Integrated("Divinity: Original Sin EE", "EoCApp.exe"),
        Integrated("Endless Space", "EndlessSpace.exe"),
        Integrated("ANNO: Mutationem", "ANNO Mutationem.exe"),
        Integrated("COCOON", "COCOON.exe"),
        Integrated("Hollywood Animal", "Hollywood Animal.exe"),
        Integrated("Dolphin", "Dolphin.exe"),
        Integrated("Citra", "citra-qt.exe"),
        Nvidia("Cyberpunk 2077", "Cyberpunk2077.exe"),
        Nvidia("S.T.A.L.K.E.R. 2", "Stalker2-Win64-Shipping.exe"),
        Nvidia("Kingdom Come: Deliverance I", "KingdomCome.exe"),
        Nvidia("Kingdom Come: Deliverance II", "KingdomCome2.exe"),
        Nvidia("Crimson Desert", "CrimsonDesert.exe"),
        Nvidia("Atomic Heart", "AtomicHeart-Win64-Shipping.exe"),
        Nvidia("Path of Exile 2", "PathOfExile2.exe"),
        Nvidia("Pacific Drive", "PenDriverPro-Win64-Shipping.exe"),
        Nvidia("Manor Lords", "ManorLords-Win64-Shipping.exe"),
        Nvidia("No Rest for the Wicked", "NoRestForTheWicked.exe"),
        Nvidia("Witcher 3 Remastered", "witcher3.exe"),
        Nvidia("Yuzu", "yuzu.exe"),
        Nvidia("RPCS3", "rpcs3.exe"),
        Nvidia("Cemu", "Cemu.exe"),
        Nvidia("Mass Effect LE", "MassEffectLauncher.exe"),
        Nvidia("Black Mesa", "bms.exe"),
        Nvidia("The Division", "TheDivision.exe"),
        Nvidia("Valheim", "valheim.exe"),
        Nvidia("V Rising", "VRising.exe"),
        Nvidia("Breathedge", "Breathedge-Win64-Shipping.exe"),
        Nvidia("Cairn", "Cairn.exe"),
        Nvidia("DREADMOOR", "Dreadmoor-Win64-Shipping.exe"),
        Nvidia("New Cycle", "New Cycle.exe"),
        Nvidia("Heroes: Olden Era", "HeroesOE.exe"),
        Nvidia("Hail to the Rainbow", "Hail to the Rainbow.exe"),
        Nvidia("Warhammer 40K Rogue Trader", "WH40KRT.exe")
    ];

    private static AppRule Integrated(string name, string image) =>
        new(name, null, PowerMode.Medium, GpuPreference.Integrated, image);
    private static AppRule Nvidia(string name, string image) =>
        new(name, null, PowerMode.Game, GpuPreference.Nvidia, image);
}
