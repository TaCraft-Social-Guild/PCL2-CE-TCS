using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL.Core.App;
using PCL.Core.App.Localization;
using PCL.Core.Minecraft.Profile;
using PCL.Core.Minecraft.Profile.Models;
using PCL.Core.Utils.Validate;

namespace PCL;

/// <summary>
///     TCS 定制：工具 → 皮肤库。
///     左边选择账户，右边查看 / 更换皮肤、管理本地收藏的皮肤，正版账号还能直接切换披风。
/// </summary>
public partial class PageToolsSkin
{
    private bool _isCapesLoading;
    private string? _capeProfileId;

    public PageToolsSkin()
    {
        InitializeComponent();
        Loaded += (_, _) => Reload();
    }

    public void Reload()
    {
        _ReloadAccounts();
        _ReloadCurrentSkin();
        _ReloadLibrary();
        _ReloadCapes();
    }

    #region 账户列表

    private void _ReloadAccounts()
    {
        PanAccounts.Children.Clear();
        foreach (var profile in ProfileService.Profiles)
        {
            var (logo, svgIcon) = _GetHead(profile);
            var item = new MyListItem
            {
                Title = profile.UserName,
                Info = ProfileUi.GetProfileInfo(profile),
                Type = MyListItem.CheckType.RadioBox,
                Logo = logo,
                SvgIcon = svgIcon,
                tag = profile,
                Margin = new Thickness(0, 0, 0, 6)
            };
            item.SetChecked(ReferenceEquals(profile, ProfileService.Current), false, false);
            item.Click += (_, _) =>
            {
                if (ReferenceEquals(profile, ProfileService.Current)) return;
                ProfileService.Select(profile);
                Reload();
            };
            PanAccounts.Children.Add(item);
            // 头像缓存还没生成时，后台补一张，别让列表一直挂着默认图标
            if (logo.Length == 0) _QueueHeadLoad(profile, item);
        }
    }

    private readonly HashSet<string> _headsLoading = new(StringComparer.Ordinal);

    private void _QueueHeadLoad(McProfile profile, MyListItem item)
    {
        if (!_headsLoading.Add(profile.ProfileId)) return;
        ModBase.RunInNewThread(() =>
        {
            try
            {
                var (texture, _) = _LoadSkin(profile);
                var headPath = _WriteHeadCache(profile, texture);
                if (headPath is null) return;
                ModBase.RunInUi(() =>
                {
                    item.Logo = headPath;
                    item.SvgIcon = string.Empty;
                });
            }
            catch
            {
                // 补头像失败就继续显示默认图标
            }
            finally
            {
                _headsLoading.Remove(profile.ProfileId);
            }
        }, "Skin Library Avatar");
    }

    /// <summary>
    ///     从皮肤贴图里裁出「头 + 帽子层」，按最近邻放大成头像缓存。
    ///     支持高清皮肤（128×128 等），避免裁错位置。
    /// </summary>
    private static string? _WriteHeadCache(McProfile profile, BitmapSource? texture)
    {
        if (string.IsNullOrWhiteSpace(profile.SkinHeadId) || texture is null) return null;
        var width = texture.PixelWidth;
        var height = texture.PixelHeight;
        if (width < 64 || height < 32) return null;

        var scale = Math.Max(1, width / 64);
        const int size = 64;
        var face = _ScaleNearest(
            new CroppedBitmap(texture, new Int32Rect(8 * scale, 8 * scale, 8 * scale, 8 * scale)), size);
        var hat = _ScaleNearest(
            new CroppedBitmap(texture, new Int32Rect(40 * scale, 8 * scale, 8 * scale, 8 * scale)), size);

        // 帽子层按 alpha 叠在脸层上
        for (var i = 0; i < face.Length; i += 4)
        {
            var alpha = hat[i + 3] / 255d;
            if (alpha <= 0) continue;
            for (var channel = 0; channel < 3; channel++)
                face[i + channel] = (byte)Math.Round(face[i + channel] * (1 - alpha) + hat[i + channel] * alpha);
            face[i + 3] = 255;
        }

        var bitmap = BitmapSource.Create(size, size, 96d, 96d, PixelFormats.Bgra32, null, face, size * 4);
        bitmap.Freeze();
        var path = Path.Combine(ModBase.pathTemp, "Cache", "Skin", "Head", profile.SkinHeadId + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(path)) encoder.Save(stream);
        return path;
    }

    /// <summary>把图片按最近邻放大到 size×size，返回 BGRA 像素。</summary>
    private static byte[] _ScaleNearest(BitmapSource source, int size)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var sourceWidth = converted.PixelWidth;
        var sourceHeight = converted.PixelHeight;
        var sourcePixels = new byte[sourceWidth * sourceHeight * 4];
        converted.CopyPixels(sourcePixels, sourceWidth * 4, 0);

        var target = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            var sourceY = y * sourceHeight / size;
            for (var x = 0; x < size; x++)
            {
                var sourceX = x * sourceWidth / size;
                Array.Copy(sourcePixels, (sourceY * sourceWidth + sourceX) * 4, target, (y * size + x) * 4, 4);
            }
        }

        return target;
    }

    /// <summary>
    ///     取档案头像。头像缓存还没生成的时候给个默认图标，
    ///     不能拿整张皮肤贴图顶替（会显示成展开的皮肤）。
    /// </summary>
    private static (string Logo, string SvgIcon) _GetHead(McProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.SkinHeadId)) return (string.Empty, "lucide/user");
        var head = Path.Combine(ModBase.pathTemp, "Cache", "Skin", "Head", profile.SkinHeadId + ".png");
        if (File.Exists(head) && new FileInfo(head).Length > 0) return (head, string.Empty);
        return (string.Empty, "lucide/user");
    }

    private void BtnAddAccount_Click(object sender, ModBase.RouteEventArgs e)
    {
        int? selected = null;
        ModBase.RunInUiWait(() => selected = ModMain.MyMsgBoxSelect(
        [
            new MyListItem
            {
                Title = Lang.Text("Launch.Account.Type.Microsoft"), Type = MyListItem.CheckType.RadioBox,
                SvgIcon = "lucide/shield-check"
            },
            new MyListItem
            {
                Title = Lang.Text("Launch.Account.Type.ThirdParty"), Type = MyListItem.CheckType.RadioBox,
                SvgIcon = "lucide/network"
            },
            new MyListItem
            {
                Title = Lang.Text("Launch.Account.Type.Offline"), Type = MyListItem.CheckType.RadioBox,
                SvgIcon = "lucide/link-2-off"
            }
        ], Lang.Text("Launch.Account.Profile.Create.SelectAuthType.Title"), Lang.Text("Common.Action.Continue"),
            Lang.Text("Common.Action.Cancel")));
        if (selected is null) return;

        if (selected.Value != 2)
        {
            // 正版 / 第三方账号要走完整的登录页面，交回启动页处理
            HintService.Hint(Lang.Text("Tools.Skin.AddAccount.LaunchPage"), HintType.Info);
            ModMain.frmMain.PageChange(FormMain.PageType.Launch);
            return;
        }

        _CreateOfflineProfile();
    }

    /// <summary>
    ///     直接在皮肤库里创建一个离线档案，不需要切回启动页。
    /// </summary>
    private void _CreateOfflineProfile()
    {
        string? userName = null;
        ModBase.RunInUiWait(() => userName = ModMain.MyMsgBoxInput(
            Lang.Text("Launch.Account.Offline.PlayerId"),
            hintText: Lang.Text("Launch.Account.Offline.PlayerId.ToolTip"),
            validateRules: [new StringLengthValidator(3, 16), new RegexValidator("([A-z]|[0-9]|_)+")],
            button1: Lang.Text("Common.Action.Continue"), button2: Lang.Text("Common.Action.Cancel")));
        if (string.IsNullOrWhiteSpace(userName)) return;

        int? uuidType = null;
        ModBase.RunInUiWait(() => uuidType = ModMain.MyMsgBoxSelect(
        [
            new MyRadioBox { Text = Lang.Text("Launch.Account.Offline.Uuid.Standard") },
            new MyRadioBox { Text = Lang.Text("Launch.Account.Offline.Uuid.Legacy") },
            new MyRadioBox { Text = Lang.Text("Common.Option.Customize") }
        ], Lang.Text("Launch.Account.Offline.UuidStandard"), Lang.Text("Common.Action.Continue"),
            Lang.Text("Common.Action.Cancel")));
        if (uuidType is null) return;

        var uuid = uuidType.Value switch
        {
            1 => ProfileUi.GetOfflineUuid(userName, isLegacy: true),
            2 => _InputCustomUuid(),
            _ => ProfileUi.GetOfflineUuid(userName)
        };
        if (string.IsNullOrWhiteSpace(uuid)) return;

        var profile = new McProfile
        {
            ProfileType = ProfileType.Offline,
            Uuid = uuid,
            UserName = userName,
            Description = "",
            AccessToken = uuid,
            ClientToken = uuid,
            ProfileId = Guid.NewGuid().ToString("N")
        };
        ProfileService.Add(profile);
        HintService.Hint(Lang.Text("Launch.Account.Profile.Created"), HintType.Success);
        Reload();
    }

    private static string? _InputCustomUuid()
    {
        string? value = null;
        ModBase.RunInUiWait(() => value = ModMain.MyMsgBoxInput(
            Lang.Text("Launch.Account.Offline.UuidStandard"),
            hintText: Lang.Text("Launch.Account.Offline.Uuid.Custom.Input.ToolTip"),
            validateRules: [new StringLengthValidator(32, 32), new RegexValidator("([A-z]|[0-9]){32}")],
            button1: Lang.Text("Common.Action.Continue"), button2: Lang.Text("Common.Action.Cancel")));
        return value?.Replace("-", "");
    }

    #endregion

    #region 当前皮肤

    private void _ReloadCurrentSkin()
    {
        var profile = ProfileService.Current;
        Skin3D.SkinSource = null;
        if (profile is null)
        {
            LabSkinName.Text = Lang.Text("Tools.Skin.NoProfile");
            LabSkinType.Text = string.Empty;
            LabSkinHint.Text = string.Empty;
            BtnChangeSkin.IsEnabled = false;
            return;
        }

        LabSkinName.Text = profile.UserName;
        LabSkinType.Text = ProfileUi.GetProfileInfo(profile);
        LabSkinHint.Text = profile.ProfileType switch
        {
            ProfileType.Microsoft => Lang.Text("Tools.Skin.Hint.Ms"),
            ProfileType.Authlib or ProfileType.YggdrasilConnect => Lang.Text("Tools.Skin.Hint.Auth"),
            _ => Lang.Text("Tools.Skin.Hint.Offline")
        };
        BtnChangeSkin.IsEnabled = profile.ProfileType is ProfileType.Microsoft or ProfileType.Offline;

        var profileId = profile.ProfileId;
        ModBase.RunInNewThread(() =>
        {
            var (texture, slim) = _LoadSkin(profile);
            ModBase.RunInUi(() =>
            {
                if (!string.Equals(ProfileService.Current?.ProfileId, profileId, StringComparison.Ordinal)) return;
                Skin3D.Slim = slim;
                Skin3D.SkinSource = texture;
            });
        }, "Skin Library Preview");
    }

    /// <summary>
    ///     取到账号当前皮肤的贴图与模型（slim 为 <c>null</c> 时由控件按贴图判断）。
    ///     正版账号优先用 Mojang 会话服务器返回的模型信息，避免自动判断出错。
    /// </summary>
    private static (BitmapSource? Texture, bool? Slim) _LoadSkin(McProfile profile)
    {
        try
        {
            var info = ModSkinLibrary.LoadSessionSkin(profile);
            if (info is { Url.Length: > 0 })
                return (_LoadImage(ModSkin.McSkinDownload(info.Url)), info.IsSlim);

            switch (profile.ProfileType)
            {
                case ProfileType.Microsoft:
                    return (_LoadImage(ModSkin.McSkinDownload(ModSkin.McSkinGetAddress(profile.Uuid, "Ms"))), null);
                case ProfileType.Authlib:
                case ProfileType.YggdrasilConnect:
                    return (_LoadImage(ModSkin.McSkinDownload(ModSkin.McSkinGetAddress(profile.Uuid, "Auth"))), null);
                default:
                {
                    // 离线账号：皮肤库里选过的本地皮肤优先
                    var offlineSkin = ModSkinLibrary.GetOfflineSkin(profile);
                    if (offlineSkin is not null) return (_LoadImage(offlineSkin), ModSkinLibrary.GetOfflineSlim(profile));

                    var uuid = string.IsNullOrWhiteSpace(profile.Uuid)
                        ? ProfileUi.GetOfflineUuid(profile.UserName)
                        : profile.Uuid;
                    var source = ModBase.pathImage + "Skins/" + ModSkin.McSkinSex(uuid) + ".png";
                    return (_LoadImage(source), null);
                }
            }
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[SkinLibrary] 读取皮肤贴图失败", ModBase.LogLevel.Debug);
            return (null, null);
        }
    }

    private void BtnChangeSkin_Click(object sender, ModBase.RouteEventArgs e)
    {
        var profile = ProfileService.Current;
        if (profile is null) return;
        // 离线账号：选一张本地皮肤文件，导入皮肤库并直接应用
        if (profile.ProfileType == ProfileType.Offline)
        {
            var skinInfo = ModSkin.McSkinSelect();
            if (!skinInfo.IsVaild) return;
            try
            {
                var item = ModSkinLibrary.Import(skinInfo.LocalFile, skinInfo.IsSlim);
                ModSkinLibrary.ApplyOfflineSkin(profile, item);
                Reload();
            }
            catch (Exception ex)
            {
                ModBase.Log(ex, "[SkinLibrary] 给离线账号更换皮肤失败", ModBase.LogLevel.Hint,
                    userSummary: Lang.Text("Tools.Skin.Import.Failed"));
            }

            return;
        }

        if (profile.ProfileType != ProfileType.Microsoft)
        {
            HintService.Hint(Lang.Text("Tools.Skin.Unsupported"), HintType.Warning);
            return;
        }

        ProfileUi.ChangeSkinMs();
    }

    private void BtnOpenFolder_Click(object sender, ModBase.RouteEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(ModSkinLibrary.DirectoryPath);
            ModBase.OpenExplorer(ModSkinLibrary.DirectoryPath);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[SkinLibrary] 打开皮肤库目录失败", ModBase.LogLevel.Hint,
                userSummary: Lang.Text("Tools.Skin.Error.OperationFailed"));
        }
    }

    private void BtnRefresh_Click(object sender, ModBase.RouteEventArgs e)
    {
        Reload();
    }

    #endregion

    #region 皮肤库

    private void _ReloadLibrary()
    {
        PanLibrary.Children.Clear();
        var items = ModSkinLibrary.List();
        LabLibraryEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in items) PanLibrary.Children.Add(_BuildLibraryItem(item));
    }

    private UIElement _BuildLibraryItem(ModSkinLibrary.SkinItem item)
    {
        var panel = new StackPanel { Width = 96, Margin = new Thickness(0, 0, 14, 14) };
        var previewImage = new Image
        {
            Source = _LoadImage(_Render3DPreview(item)),
            Stretch = System.Windows.Media.Stretch.Uniform,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(previewImage, BitmapScalingMode.HighQuality);
        panel.Children.Add(new Border
        {
            Width = 88,
            Height = 150,
            CornerRadius = new CornerRadius(6),
            Background = (System.Windows.Media.Brush)FindResource("ColorBrushBackground"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = previewImage
        });
        panel.Children.Add(new TextBlock
        {
            Text = item.Name,
            FontSize = 12,
            Margin = new Thickness(0, 6, 0, 0),
            Width = 88,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = item.Name + (item.IsSlim ? "  (Alex)" : "  (Steve)")
        });
        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var apply = new MyIconButton
        {
            SvgIcon = "lucide/circle-check",
            Width = 24,
            Height = 24,
            Theme = MyIconButton.Themes.Black,
            ToolTip = Lang.Text("Tools.Skin.Library.Apply"),
            Margin = new Thickness(0, 0, 6, 0)
        };
        apply.Click += (_, _) =>
        {
            if (ProfileService.Current is not { } profile)
            {
                HintService.Hint(Lang.Text("Tools.Skin.NoProfile"), HintType.Warning);
                return;
            }

            ModSkinLibrary.ApplyToProfile(profile, item);
            Reload();
        };
        var delete = new MyIconButton
        {
            SvgIcon = "lucide/trash-2",
            Width = 24,
            Height = 24,
            Theme = MyIconButton.Themes.Red,
            ToolTip = Lang.Text("Tools.Skin.Library.Delete")
        };
        delete.Click += (_, _) =>
        {
            if (ModMain.MyMsgBox(Lang.Text("Tools.Skin.Library.Delete.Confirm", item.Name),
                    Lang.Text("Tools.Skin.Library.Delete.Title"), Lang.Text("Common.Action.Confirm"),
                    Lang.Text("Common.Action.Cancel"), isWarn: true) != 1) return;
            ModSkinLibrary.Delete(item);
            _ReloadLibrary();
        };
        buttons.Children.Add(apply);
        buttons.Children.Add(delete);
        panel.Children.Add(buttons);
        return panel;
    }

    private void BtnImport_Click(object sender, ModBase.RouteEventArgs e)
    {
        var skinInfo = ModSkin.McSkinSelect();
        if (!skinInfo.IsVaild) return;
        try
        {
            var item = ModSkinLibrary.Import(skinInfo.LocalFile, skinInfo.IsSlim);
            HintService.Hint(Lang.Text("Tools.Skin.Import.Success", item.Name), HintType.Success);
            _ReloadLibrary();
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[SkinLibrary] 导入皮肤失败", ModBase.LogLevel.Hint,
                userSummary: Lang.Text("Tools.Skin.Import.Failed"));
        }
    }

    #endregion

    #region 披风

    private void _ReloadCapes()
    {
        PanCapes.Children.Clear();
        var profile = ProfileService.Current;
        if (profile is null)
        {
            LabCapeHint.Text = Lang.Text("Tools.Skin.NoProfile");
            return;
        }

        if (profile.ProfileType != ProfileType.Microsoft)
        {
            LabCapeHint.Text = Lang.Text("Tools.Skin.Capes.Unsupported");
            return;
        }

        LabCapeHint.Text = Lang.Text("Tools.Skin.Capes.Loading");
        if (_isCapesLoading) return;
        _isCapesLoading = true;
        var profileId = profile.ProfileId;
        ModBase.RunInNewThread(() =>
        {
            try
            {
                var capes = ModSkinLibrary.LoadMsCapes(profile);
                ModBase.RunInUi(() =>
                {
                    if (!string.Equals(ProfileService.Current?.ProfileId, profileId, StringComparison.Ordinal)) return;
                    _ShowCapes(profile, capes);
                });
            }
            catch (Exception ex)
            {
                ModBase.Log(ex, "[SkinLibrary] 获取披风列表失败", ModBase.LogLevel.Hint,
                    userSummary: Lang.Text("Tools.Skin.Capes.LoadFailed"));
                ModBase.RunInUi(() => LabCapeHint.Text = Lang.Text("Tools.Skin.Capes.LoadFailed"));
            }
            finally
            {
                _isCapesLoading = false;
            }
        }, "Skin Library Capes");
    }

    private void _ShowCapes(McProfile profile, List<ModSkinLibrary.CapeItem> capes)
    {
        PanCapes.Children.Clear();
        LabCapeHint.Text = capes.Count == 0 ? Lang.Text("Tools.Skin.Capes.Empty") : Lang.Text("Tools.Skin.Capes.Hint");
        foreach (var cape in capes) PanCapes.Children.Add(_BuildCapeItem(profile, cape));
        if (capes.Any(item => item.IsActive)) PanCapes.Children.Add(_BuildCapeNoneItem(profile));
    }

    private UIElement _BuildCapeItem(McProfile profile, ModSkinLibrary.CapeItem cape)
    {
        var panel = new StackPanel { Width = 88, Margin = new Thickness(0, 0, 14, 14), Cursor = Cursors.Hand };
        var border = new Border
        {
            Width = 66,
            Height = 102,
            CornerRadius = new CornerRadius(6),
            Background = (System.Windows.Media.Brush)FindResource("ColorBrushBackground"),
            BorderThickness = new Thickness(cape.IsActive ? 2 : 0),
            BorderBrush = (System.Windows.Media.Brush)FindResource("ColorBrush2"),
            Child = new Image
            {
                Source = _LoadImage(cape.ThumbPath),
                Stretch = System.Windows.Media.Stretch.Uniform,
                SnapsToDevicePixels = true
            }
        };
        panel.Children.Add(border);
        panel.Children.Add(new TextBlock
        {
            Text = cape.Name,
            FontSize = 12,
            Margin = new Thickness(0, 6, 0, 0),
            Width = 88,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = cape.Name
        });
        if (cape.IsActive)
            panel.Children.Add(new TextBlock
            {
                Text = Lang.Text("Tools.Skin.Capes.Current"),
                FontSize = 11,
                Opacity = 0.7,
                Width = 88,
                TextAlignment = TextAlignment.Center
            });
        panel.MouseLeftButtonUp += (_, _) => _SwitchCape(profile, cape.Id, cape.Name);
        return panel;
    }

    private UIElement _BuildCapeNoneItem(McProfile profile)
    {
        var panel = new StackPanel { Width = 88, Margin = new Thickness(0, 0, 14, 14), Cursor = Cursors.Hand };
        panel.Children.Add(new Border
        {
            Width = 66,
            Height = 102,
            CornerRadius = new CornerRadius(6),
            Background = (System.Windows.Media.Brush)FindResource("ColorBrushBackground"),
            Child = new TextBlock
            {
                Text = Lang.Text("Tools.Skin.Capes.None"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.5
            }
        });
        panel.Children.Add(new TextBlock
        {
            Text = Lang.Text("Tools.Skin.Capes.None"),
            FontSize = 12,
            Margin = new Thickness(0, 6, 0, 0),
            Width = 88,
            TextAlignment = TextAlignment.Center
        });
        panel.MouseLeftButtonUp += (_, _) => _SwitchCape(profile, null, Lang.Text("Tools.Skin.Capes.None"));
        return panel;
    }

    private void _SwitchCape(McProfile profile, string? capeId, string displayName)
    {
        if (_capeProfileId == profile.ProfileId) return;
        _capeProfileId = profile.ProfileId;
        ModBase.RunInNewThread(() =>
        {
            try
            {
                HintService.Hint(Lang.Text("Launch.Skin.Cape.Changing"));
                ModSkinLibrary.ApplyMsCape(profile, capeId);
                ModBase.Log($"[SkinLibrary] 披风已切换：{displayName}");
                ModBase.RunInUi(_ReloadCapes);
            }
            catch (Exception ex)
            {
                ModBase.Log(ex, "[SkinLibrary] 切换披风失败", ModBase.LogLevel.Hint,
                    userSummary: Lang.Text("Launch.Skin.Cape.ChangeFailed"));
            }
            finally
            {
                _capeProfileId = null;
            }
        }, "Skin Library Cape");
    }

    #endregion

    #region 工具

    /// <summary>
    ///     把皮肤离屏渲染成 3D 立绘缩略图（含第二层），结果按皮肤缓存到临时目录。
    /// </summary>
    private static string? _Render3DPreview(ModSkinLibrary.SkinItem item)
    {
        var key = "thumb3d_v2_" + _Hash(item.FilePath) + (item.IsSlim ? "_slim" : "_classic");
        var cached = Path.Combine(ModBase.pathTemp, "Cache", "SkinView", key + ".png");
        if (File.Exists(cached)) return cached;

        var texture = _LoadImage(item.FilePath);
        if (texture is null) return null;

        const int width = 88;
        const int height = 150;
        const int scale = 2;
        var control = new MySkin3D
        {
            Width = width,
            Height = height,
            AutoRotate = false,
            Yaw = -24,
            Pitch = 6,
            Slim = item.IsSlim,
            SkinSource = texture
        };
        control.Measure(new Size(width, height));
        control.Arrange(new Rect(0, 0, width, height));
        control.UpdateLayout();

        var bitmap = new RenderTargetBitmap(width * scale, height * scale, 96d * scale, 96d * scale,
            PixelFormats.Pbgra32);
        bitmap.Render(control);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
        using (var stream = File.Create(cached)) encoder.Save(stream);
        return cached;
    }

    private static string _Hash(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes, 0, 8).ToLowerInvariant();
    }

    private static BitmapImage? _LoadImage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[SkinLibrary] 加载图片失败：" + path, ModBase.LogLevel.Debug);
            return null;
        }
    }

    #endregion
}
