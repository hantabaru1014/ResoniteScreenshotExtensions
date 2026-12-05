using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using HarmonyLib;
using ResoniteModLoader;
using System;
using System.Threading.Tasks;

namespace ResoniteScreenshotExtensions;

public partial class ResoniteScreenshotExtensions : ResoniteMod
{
    // PhotoAutosavePath へのインベントリ自動保存を引き受け、解像度を上限まで縮小した写真を保存する。
    // ワールド上の写真と PC への保存は元の解像度のまま。
    [HarmonyPatch(typeof(PhotoMetadata))]
    class PhotoMetadata_InventorySave_Patch
    {
        static readonly TimeSpan TEXTURE_LOAD_TIMEOUT = TimeSpan.FromSeconds(60);

        sealed class InventorySaveState
        {
            public Uri Url { get; }
            public string Path { get; }
            public int MaxHeight { get; }
            public string Extension { get; }

            public InventorySaveState(Uri url, string path, int maxHeight, string extension)
            {
                Url = url;
                Path = path;
                MaxHeight = maxHeight;
                Extension = extension;
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch("RunExport")]
        static void RunExport_Prefix(PhotoMetadata __instance, ref bool autoSave, out InventorySaveState? __state)
        {
            __state = null;
            try
            {
                if (!autoSave) return;
                var config = _config;
                if (config == null || !config.GetValue(EnabledKey)) return;
                var maxHeight = config.GetValue(InventoryPhotoMaxHeightKey);
                if (maxHeight <= 0) return;

                var settings = Settings.GetActiveSetting<PhotoCaptureSettings>();
                var autosavePath = settings?.PhotoAutosavePath.Value;
                if (settings == null || string.IsNullOrEmpty(autosavePath)) return;

                var url = __instance.Slot.GetComponent<StaticTexture2D>()?.URL.Value;
                if (url == null) return;

                var path = PhotoCaptureSettings.GeneratePhotoPath(autosavePath, __instance.World, __instance.TimeTaken.Value.ToLocalTime(), __instance.LocationName.Value, __instance.AppVersion.Value);
                __state = new InventorySaveState(url, path, maxHeight, settings.EncodeFormat.Value.ToExtension());
                // 公式のインベントリ保存を無効化し、Postfix で代わりに保存する
                autoSave = false;
            }
            catch (Exception ex)
            {
                Error("Exception preparing inventory save:\n" + ex);
                __state = null;
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch("RunExport")]
        static void RunExport_Postfix(PhotoMetadata __instance, ref Task __result, InventorySaveState? __state)
        {
            if (__state == null) return;

            var original = __result;
            var state = __state;
            // spawn 権限のないワールドでは Export() の完了後に写真の Slot が destroy されるため、
            // 返す Task にインベントリ保存を含めて、保存が終わるまで Slot を生かしておく
            __result = __instance.StartGlobalTask(async () =>
            {
                try
                {
                    await original;
                }
                catch (Exception ex)
                {
                    Error("Exception in original export:\n" + ex);
                }
                await SaveToInventory(__instance, state);
            });
        }

        static async Task SaveToInventory(PhotoMetadata photo, InventorySaveState state)
        {
            Uri? resizedUrl = null;
            try
            {
                await new ToBackground();
                resizedUrl = await CreateResizedAsset(photo.Engine, state.Url, state.MaxHeight, state.Extension);
            }
            catch (Exception ex)
            {
                Error("Failed to resize photo for inventory. Saving the original resolution instead:\n" + ex);
            }
            await new ToWorld();

            var original = photo.Slot;
            if (original == null || original.IsDestroyed)
            {
                Error("Photo slot was destroyed before saving to inventory.");
                return;
            }

            Slot? copy = null;
            try
            {
                var target = original;
                if (resizedUrl != null)
                {
                    try
                    {
                        copy = CreateResizedCopy(photo, resizedUrl);
                        if (await WaitForTextureLoaded(copy))
                        {
                            target = copy;
                        }
                        else
                        {
                            Error("Resized photo texture did not load in time. Saving the original resolution instead.");
                        }
                    }
                    catch (Exception ex)
                    {
                        Error("Failed to create resized photo. Saving the original resolution instead:\n" + ex);
                    }
                }
                if (target == original && !await WaitForTextureLoaded(original))
                {
                    Error("Photo texture did not load in time. Trying to save anyway.");
                }

                var path = state.Path;
                UniLog.Log("Autosaving photo to path: " + path);
                await ItemHelper.SaveItemAndSync(target, saveRoot: true, r => r.Path = path);
            }
            catch (Exception ex)
            {
                Error("Exception saving photo to inventory:\n" + ex);
                NotificationMessage.SpawnTextMessage($"[ScreenshotExtensions] Failed saving photo to inventory: {ex.Message}", colorX.Red);
            }
            finally
            {
                if (copy != null && !copy.IsDestroyed)
                {
                    copy.Destroy();
                }
            }
        }

        // 縮小が不要な場合は null を返す
        static async Task<Uri?> CreateResizedAsset(Engine engine, Uri url, int maxHeight, string extension)
        {
            var file = await engine.AssetManager.GatherAssetFile(url, 100f);
            if (file == null) throw new InvalidOperationException("Failed to gather photo asset file: " + url);

            var bitmap = Bitmap2D.Load(file, false);
            if (bitmap.Size.y <= maxHeight) return null;

            var width = Math.Max(1, (int)Math.Round((double)bitmap.Size.x * maxHeight / bitmap.Size.y));
            var resized = bitmap.GetRescaled(new int2(width, maxHeight), mipmaps: false, filtering: Filtering.Lanczos3);
            Msg($"Resized photo for inventory: {bitmap.Size.x}x{bitmap.Size.y} -> {width}x{maxHeight}");
            return await engine.LocalDB.SaveAssetAsync(resized, extension);
        }

        // ワールド上の写真はそのままにするため、ローカルの複製を作ってテクスチャを差し替える
        static Slot CreateResizedCopy(PhotoMetadata photo, Uri resizedUrl)
        {
            var parent = photo.LocalUserRoot?.Slot ?? photo.World.RootSlot;
            var copy = photo.Slot.Duplicate(parent, keepGlobalTransform: false, duplicateAsLocal: true);
            copy.LocalPosition = new float3(0f, -10000f, 0f);
            var texture = copy.GetComponent<StaticTexture2D>() ?? throw new InvalidOperationException("StaticTexture2D not found on duplicated photo.");
            texture.URL.Value = resizedUrl;
            return copy;
        }

        static async Task<bool> WaitForTextureLoaded(Slot slot)
        {
            var texture = slot.GetComponent<StaticTexture2D>();
            if (texture == null) return false;

            var deadline = DateTime.UtcNow + TEXTURE_LOAD_TIMEOUT;
            while (texture.Asset == null || texture.Asset.LoadState != AssetLoadState.FullyLoaded)
            {
                if (slot.IsDestroyed || DateTime.UtcNow > deadline) return false;
                await default(NextUpdate);
            }
            return true;
        }
    }
}
