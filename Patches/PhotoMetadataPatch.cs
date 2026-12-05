using Elements.Assets;
using Elements.Core;
using FreeImageAPI;
using FrooxEngine;
using HarmonyLib;
using MimeDetective;
using ResoniteModLoader;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static ResoniteScreenshotExtensions.DiscordWebhookClient;

namespace ResoniteScreenshotExtensions;

public partial class ResoniteScreenshotExtensions : ResoniteMod
{
    [HarmonyPatch(typeof(PhotoMetadata))]
    class PhotoMetadata_Patch
    {
        const string MENU_ITEM_TAG = "RSE_POST_TO_DISCORD";
        static readonly Uri DISCORD_ICON_URI = new Uri("resdb:///f6c1a66250d366d213789faefab59a9ec6ac6334e6c4be0af254680c148810dc.png");
        static readonly SemaphoreSlim _fileSemaphore = new SemaphoreSlim(1, 1);

        static void PostToDiscord(Metadata metadata, string filePath)
        {
            if (_config == null || (_config.GetValue(DiscordWebhookUrlKey) ?? "").Length == 0) return;

            var fields = new List<EmbedField>();
            if (_config.GetValue(DiscordWebhookEmbedLocationNameKey))
            {
                fields.Add(new EmbedField("LocationName", SanitizeText(metadata.LocationName)));
            }
            if (_config.GetValue(DiscordWebhookEmbedLocationHostKey))
            {
                fields.Add(new EmbedField("LocationHost", SanitizeText(metadata.LocationHost.Name ?? metadata.LocationHost.Id)));
            }
            fields.Add(new EmbedField("TakenBy", SanitizeText(metadata.TakenBy.Name ?? metadata.TakenBy.Id)));
            var unixTimestamp = (int)metadata.TimeTaken.ToUniversalTime().Subtract(new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            fields.Add(new EmbedField("TimeTaken", $"<t:{unixTimestamp}>"));
            if (_config.GetValue(DiscordWebhookEmbedUsersKey))
            {
                fields.Add(new EmbedField("Users", metadata.UserInfos.Select(u => SanitizeText(u.User.Name ?? u.User.Id)).Aggregate((acc, curr) => $"{acc}, {curr}")));
            }

            var client = new DiscordWebhookClient(_config?.GetValue(DiscordWebhookUrlKey) ?? "");
            try
            {
                _ = client.SendImageWithMetadata(filePath, fields).ContinueWith(t =>
                {
                    if (t.IsFaulted)
                    {
                        Error("Failed to send image to Discord: " + t.Exception);
                    }
                    else
                    {
                        if (t.Result)
                        {
                            Msg("Image sent to Discord successfully.");
                        }
                        else
                        {
                            Error("Failed to send image to Discord");
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                Error(ex);
            }
        }

        static FREE_IMAGE_FORMAT GetFIF(ImageFormat format)
        {
            return format switch
            {
                ImageFormat.JPEG => FREE_IMAGE_FORMAT.FIF_JPEG,
                ImageFormat.WEBP => FreeImage.GetFIFFromFormat("webp"),
                ImageFormat.PNG => FREE_IMAGE_FORMAT.FIF_PNG,
                _ => FREE_IMAGE_FORMAT.FIF_JPEG
            };
        }

        static FREE_IMAGE_SAVE_FLAGS GetSaveFlags(ImageFormat format)
        {
            return format switch
            {
                ImageFormat.JPEG => (FREE_IMAGE_SAVE_FLAGS)95 | FREE_IMAGE_SAVE_FLAGS.JPEG_SUBSAMPLING_444 | FREE_IMAGE_SAVE_FLAGS.JPEG_PROGRESSIVE,
                ImageFormat.WEBP => (_config?.GetValue(LossyWebpKey) ?? false) ? (FREE_IMAGE_SAVE_FLAGS)_config.GetValue(LossyWebpQualityKey) : FREE_IMAGE_SAVE_FLAGS.WEBP_LOSSLESS,
                ImageFormat.PNG => (FREE_IMAGE_SAVE_FLAGS)4,
                _ => FREE_IMAGE_SAVE_FLAGS.DEFAULT
            };
        }

        static void SaveImage(Metadata metadata, string srcPath, string dstPath, ImageFormat format)
        {
            bool shouldSaveMetadata = _config?.GetValue(SavePhotoMetadataToFileKey) ?? false;
            bool isLinux = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux);

            try
            {
                string srcExt = Path.GetExtension(srcPath).ToLower();
                string dstExt = Path.GetExtension(dstPath).ToLower();
                bool formatsMatch = (srcExt == ".jpg" && dstExt == ".jpg") ||
                                    (srcExt == ".jpeg" && dstExt == ".jpg") ||
                                    (srcExt == ".png" && dstExt == ".png") ||
                                    (srcExt == ".webp" && dstExt == ".webp");

                if (formatsMatch && !(format == ImageFormat.WEBP && LossyWebpKey.Value))
                {
                    if (shouldSaveMetadata)
                    {
                        int width, height;
                        bool isTransparent;
                        using (var bmp = new FreeImageBitmap(srcPath))
                        {
                            width = bmp.Width;
                            height = bmp.Height;
                            isTransparent = bmp.IsTransparent;
                        }
                        byte[] origBytes = File.ReadAllBytes(srcPath);
                        byte[] injected = MetadataInjector.InjectXmp(origBytes, format, metadata, width, height, isTransparent);
                        File.WriteAllBytes(dstPath, injected);
                    }
                    else
                    {
                        File.Copy(srcPath, dstPath, true);
                    }
                    return;
                }
            }
            catch (Exception ex)
            {
                Msg($"Fast copy directly failed: {ex.Message}. Falling back to full pipeline.");
            }

            try
            {
                using (var bmp = new FreeImageBitmap(srcPath))
                {
                    int width = bmp.Width;
                    int height = bmp.Height;
                    bool isTransparent = bmp.IsTransparent;

                    var imgType = bmp.ImageType;
                    if (imgType == FREE_IMAGE_TYPE.FIT_RGBF || imgType == FREE_IMAGE_TYPE.FIT_RGBAF)
                    {
                        bmp.TmoDrago03(0, 0);
                    }

                    if (format == ImageFormat.JPEG)
                    {
                        if (bmp.IsTransparent || bmp.ColorDepth > 24)
                        {
                            bmp.ConvertColorDepth(FREE_IMAGE_COLOR_DEPTH.FICD_24_BPP);
                        }
                    }

                    byte[] finalBytes;
                    using (var ms = new MemoryStream())
                    {
                        bmp.Save(ms, GetFIF(format), GetSaveFlags(format));
                        finalBytes = ms.ToArray();
                    }

                    if (shouldSaveMetadata)
                    {
                        finalBytes = MetadataInjector.InjectXmp(finalBytes, format, metadata, width, height, isTransparent);
                    }

                    File.WriteAllBytes(dstPath, finalBytes);
                }
            }
            catch (Exception ex)
            {
                if (isLinux)
                {
                    Msg($"FreeImage conversion failed: {ex.Message}. Copying original format file instead.");
                    string srcExt = Path.GetExtension(srcPath).ToLower();
                    string realDstPath = Path.ChangeExtension(dstPath, srcExt);

                    if (shouldSaveMetadata)
                    {
                        int width, height;
                        bool isTransparent;
                        using (var bmp = new FreeImageBitmap(srcPath))
                        {
                            width = bmp.Width;
                            height = bmp.Height;
                            isTransparent = bmp.IsTransparent;
                        }
                        byte[] origBytes = File.ReadAllBytes(srcPath);
                        byte[] injected = MetadataInjector.InjectXmp(origBytes, srcExt switch
                        {
                            ".jpg" => ImageFormat.JPEG,
                            ".jpeg" => ImageFormat.JPEG,
                            ".png" => ImageFormat.PNG,
                            ".webp" => ImageFormat.WEBP,
                            _ => format
                        }, metadata, width, height, isTransparent);
                        File.WriteAllBytes(realDstPath, injected);
                    }
                    else
                    {
                        File.Copy(srcPath, realDstPath, true);
                    }
                }
                else
                {
                    throw;
                }
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch("RunExport")]
        static void RunExport_Prefix(PhotoMetadata __instance, out ScreenshotSaveClaim? __state)
        {
            __state = null;
            try
            {
                if (!(_config?.GetValue(EnabledKey) ?? false)) return;
                __state =ClaimScreenshot(__instance.TimeTaken.Value);
            }
            catch (Exception ex)
            {
                Error("Exception claiming screenshot:\n" + ex);
                __state?.Fail();
                __state = null;
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch("RunExport")]
        static void RunExport_Postfix(PhotoMetadata __instance, ScreenshotSaveClaim? __state)
        {
            if (__state == null) return;

            var claim = __state;
            try
            {
                // MEMO: spawn権限のないワールドでは写真のSlotがdestroyされてしまうため、photoMetadataへの参照が確実にあるタイミングで情報を取得しておく
                var metadata = new Metadata(__instance);
                var tex = __instance.Slot.GetComponent<StaticTexture2D>();
                var url = tex?.URL.Value;
                var engine = __instance.Engine;
                var timeTaken = claim.TimeTaken;

                // PhotoMetadata を GenericOperatingSystemConnector.NotifyOfScreenshot に確実に渡すのが面倒なのでここで代替する
                __instance.StartGlobalTask(async () =>
                {
                    var saved = false;
                    try
                    {
                        saved = await SaveScreenshot(engine, url, metadata, timeTaken.ToLocalTime());
                    }
                    catch (Exception ex)
                    {
                        Error("Exception saving screenshot:\n" + ex);
                        _config?.Set(EnabledKey, false);
                        NotificationMessage.SpawnTextMessage($"[ScreenshotExtensions] Failed saving screenshot: {ex.Message}", colorX.Red);
                    }

                    if (saved)
                    {
                        claim.Complete();
                    }
                    else
                    {
                        claim.Fail();
                    }
                });
            }
            catch (Exception ex)
            {
                Error("Exception starting screenshot save:\n" + ex);
                claim.Fail();
            }
        }

        static async Task<bool> SaveScreenshot(Engine engine, Uri? url, Metadata metadata, DateTime timeTaken)
        {
            if (url is null) return false;

            await new ToBackground();
            // キャッシュが効いてるはずなので重複して実行しても大してコストはかからない認識
            var tmpPath = await engine.AssetManager.GatherAssetFile(url, 100f);
            if (tmpPath is null) return false;

            string pictures = _config?.GetValue(CustomSavePathKey) ?? "";
            if (string.IsNullOrWhiteSpace(pictures))
            {
                pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            }
            if (string.IsNullOrWhiteSpace(pictures))
            {
                pictures = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }
            if (string.IsNullOrWhiteSpace(pictures))
            {
                pictures = AppContext.BaseDirectory;
            }

            pictures = Path.Combine(pictures, engine.Cloud.Platform.Name);
            if (_config?.GetValue(DigFolderWhenSavingKey) ?? false)
            {
                pictures = Path.Combine(pictures, timeTaken.ToString("yyyy-MM"));
            }
            Directory.CreateDirectory(pictures);

            string filename = timeTaken.ToString("yyyy-MM-dd HH.mm.ss");
            var format = _config?.GetValue(ImageFormatKey) ?? ImageFormat.JPEG;
            string extension = _keepOriginalScreenshotFormat ? Path.GetExtension(tmpPath) : format switch
            {
                ImageFormat.JPEG => ".jpg",
                ImageFormat.WEBP => ".webp",
                ImageFormat.PNG => ".png",
                _ => ".jpg"
            };
            if (string.IsNullOrWhiteSpace(extension))
            {
                FileType fileType = new FileInfo(tmpPath).GetFileType();
                if (fileType != null)
                    extension = "." + fileType.Extension;
            }
            extension = extension.ToLower();
            await _fileSemaphore.WaitAsync().ConfigureAwait(false);
            try
            {
                int num = 1;
                string str1;
                do
                {
                    string str2 = filename;
                    if (num > 1)
                        str2 += string.Format("-{0}", num);
                    str1 = Path.Combine(pictures, str2 + extension);
                    num++;
                }
                while (File.Exists(str1));

                Msg($"Saving screenshot to: {str1}");

                if (_keepOriginalScreenshotFormat)
                {
                    if (extension != ".jpg" && extension != ".webp" && extension != ".png")
                    {
                        File.Copy(tmpPath, str1);
                        File.SetAttributes(str1, FileAttributes.Normal);
                        Msg($"{str1} is an unsupported format, so metadata was not saved.");
                    }
                    else
                    {
                        var extFormat = extension switch
                        {
                            ".jpg" => ImageFormat.JPEG,
                            ".webp" => ImageFormat.WEBP,
                            ".png" => ImageFormat.PNG,
                            _ => ImageFormat.JPEG
                        };
                        SaveImage(metadata, tmpPath, str1, extFormat);
                    }
                }
                else
                {
                    SaveImage(metadata, tmpPath, str1, format);
                }
            }
            finally
            {
                _fileSemaphore.Release();
            }

            // SaveImage は高速コピー時に早期 return するため、自動アップロードは保存経路に関係なくここで行う
            if (_config?.GetValue(DiscordWebhookAutoUploadKey) ?? false)
            {
                PostToDiscord(metadata, tmpPath);
            }
            return true;
        }

        // GenerateMenuItems は PhotoMetadata と VideoMetadata の共通基底クラスにあるので、PhotoMetadata のときだけ処理する
        [HarmonyPostfix]
        [HarmonyPatch(typeof(CameraMediaMetadataBase), nameof(CameraMediaMetadataBase.GenerateMenuItems))]
        static void GenerateMenuItems_Postfix(CameraMediaMetadataBase __instance, ContextMenu menu)
        {
            try
            {
                GenerateMenuItems(__instance, menu);
            }
            catch (Exception ex)
            {
                Error(ex);
            }
        }

        static void GenerateMenuItems(CameraMediaMetadataBase metadataBase, ContextMenu menu)
        {
            if (metadataBase is not PhotoMetadata photoMetadata) return;
            if (!(_config?.GetValue(DiscordWebhookGenerateMenuKey) ?? false) || (_config.GetValue(DiscordWebhookUrlKey) ?? "").Length == 0) return;
            if (!photoMetadata.Enabled) return;

            var item = menu.Slot.GetComponentInChildren<ContextMenuItem>((i) => i.Slot.Tag == MENU_ITEM_TAG);
            if (item == null)
            {
                item = menu.AddItem("Post to Discord", DISCORD_ICON_URI, null);
                item.Slot.Tag = MENU_ITEM_TAG;
            }
            item.Button.LocalPressed += (button, eventData) =>
            {
                photoMetadata.LocalUser.CloseContextMenu(null!);
                Msg("Posting to Discord...");
                photoMetadata.StartGlobalTask(async () =>
                {
                    var tex = photoMetadata.Slot.GetComponent<StaticTexture2D>();
                    var url = tex?.URL.Value;
                    if (url is null) return;

                    await new ToBackground();
                    var tmpPath = await photoMetadata.Engine.AssetManager.GatherAssetFile(url, 100f);
                    if (tmpPath is null) return;

                    PostToDiscord(new Metadata(photoMetadata), tmpPath);
                });
            };
        }

        private static string SanitizeText(string text)
        {
            return new StringRenderTree(text).GetRawString().Replace("\\", "");
        }
    }
}
