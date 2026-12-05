using HarmonyLib;
using ResoniteModLoader;
using System;

namespace ResoniteScreenshotExtensions;

public partial class ResoniteScreenshotExtensions : ResoniteMod
{
    public override string Name => "ResoniteScreenshotExtensions";
    public override string Author => "hantabaru1014";
    public override string Version => "2.4.0";
    public override string Link => "https://github.com/hantabaru1014/ResoniteScreenshotExtensions";

    [AutoRegisterConfigKey]
    public static readonly ModConfigurationKey<bool> EnabledKey =
        new ModConfigurationKey<bool>("Enabled", "Mod enabled", () => true);
    [AutoRegisterConfigKey]
    public static readonly ModConfigurationKey<ImageFormat> ImageFormatKey =
        new ModConfigurationKey<ImageFormat>("ImageFormat", "Image format of screenshot to save", () => ImageFormat.JPEG);
    [AutoRegisterConfigKey]
    public static readonly ModConfigurationKey<bool> LossyWebpKey =
        new ModConfigurationKey<bool>("LossyWebp", "Save in Lossy when saving in Webp", () => false);
    [AutoRegisterConfigKey]
    public static readonly ModConfigurationKey<int> LossyWebpQualityKey =
        new ModConfigurationKey<int>("LossyWebpQuality", "└ Lossy webp quality", () => 80);
    [AutoRegisterConfigKey]
    public static readonly ModConfigurationKey<bool> SavePhotoMetadataToFileKey =
        new ModConfigurationKey<bool>("SavePhotoMetadataToFile", "Save PhotoMetadata to file", () => true);
    [AutoRegisterConfigKey]
    public static readonly ModConfigurationKey<bool> LoadPhotoMetadataFromFileKey =
        new ModConfigurationKey<bool>("LoadPhotoMetadataFromFile", "Load PhotoMetadata from file", () => true);
    [AutoRegisterConfigKey]
    public static readonly ModConfigurationKey<string> CustomSavePathKey =
        new ModConfigurationKey<string>("CustomSavePath", "Custom save path (leave empty for default Pictures folder)", () => "");
    [AutoRegisterConfigKey]
    public static readonly ModConfigurationKey<bool> DigFolderWhenSavingKey =
        new ModConfigurationKey<bool>("DigFolderWhenSaving", "Dig the folder by month and date when saving", () => true);
    [AutoRegisterConfigKey]
    public static readonly ModConfigurationKey<int> InventoryPhotoMaxHeightKey =
        new ModConfigurationKey<int>("InventoryPhotoMaxHeight", "Max height (px) of photos auto-saved to inventory. Photos saved to PC keep the original resolution (0 = disabled)", () => 0);
    [AutoRegisterConfigKey]
    public static readonly ModConfigurationKey<string> DiscordWebhookUrlKey =
        new ModConfigurationKey<string>("DiscordWebhookUrl", "Discord Webhook URL", () => "");
    [AutoRegisterConfigKey]
    public static readonly ModConfigurationKey<bool> DiscordWebhookGenerateMenuKey =
        new ModConfigurationKey<bool>("DiscordWebhookGenerateMenu", "└ Generate menu item for post to Discord", () => false);
    [AutoRegisterConfigKey]
    public static readonly ModConfigurationKey<bool> DiscordWebhookAutoUploadKey =
        new ModConfigurationKey<bool>("DiscordWebhookAutoUpload", "└ Auto upload when save screenshot", () => false);
    [AutoRegisterConfigKey]
    public static readonly ModConfigurationKey<bool> DiscordWebhookEmbedLocationNameKey =
        new ModConfigurationKey<bool>("DiscordWebhookEmbedLocationName", "└ Embed LocationName", () => true);
    [AutoRegisterConfigKey]
    public static readonly ModConfigurationKey<bool> DiscordWebhookEmbedLocationHostKey =
        new ModConfigurationKey<bool>("DiscordWebhookEmbedLocationHost", "└ Embed LocationHost", () => true);
    [AutoRegisterConfigKey]
    public static readonly ModConfigurationKey<bool> DiscordWebhookEmbedUsersKey =
        new ModConfigurationKey<bool>("DiscordWebhookEmbedUsers", "└ Embed users", () => true);

    private static bool _keepOriginalScreenshotFormat = false;
    private static ModConfiguration? _config;

    public enum ImageFormat
    {
        JPEG, WEBP, PNG
    }

    public override void OnEngineInit()
    {
        _config = GetConfiguration();
        ApplyPatches();
    }

    private static void ApplyPatches()
    {
        Harmony harmony = new Harmony("dev.baru.resonite.ResoniteScreenshotExtensions");
        try
        {
            harmony.PatchAll(typeof(ResoniteScreenshotExtensions).Assembly);
        }
        catch (Exception ex)
        {
            Error("Failed to apply patches. All patches have been reverted and Resonite's default behavior will be used.\n" + ex);
            try
            {
                harmony.UnpatchAll(harmony.Id);
            }
            catch (Exception unpatchEx)
            {
                Error("Failed to revert patches:\n" + unpatchEx);
            }
        }
    }
}
