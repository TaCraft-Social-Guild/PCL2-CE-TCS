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
            var item = new MyListItem
            {
                Title = profile.UserName,
                Info = ProfileUi.GetProfileInfo(profile),
                Type = MyListItem.CheckType.RadioBox,
                Logo = _GetHeadPath(profile),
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
        }
    }

    private static string _GetHeadPath(McProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.SkinHeadId))
        {
            var head = Path.Combine(ModBase.pathTemp, "Cache", "Skin", "Head", profile.SkinHeadId + ".png");
            if (File.Exists(head)) return head;
        }

        var sex = string.IsNullOrWhiteSpace(profile.Uuid) ? "Steve" : ModSkin.McSkinSex(profile.Uuid);
        return ModBase.pathImage + "Skins/" + sex + ".png";
    }

    private void BtnAddAccount_Click(object sender, MouseButtonEventArgs e)
    {
        ProfileUi.CreateProfile();
    }

    #endregion

    #region 当前皮肤

    private void _ReloadCurrentSkin()
    {
        var profile = ProfileService.Current;
        ImgSkin.Source = null;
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
        BtnChangeSkin.IsEnabled = profile.ProfileType == ProfileType.Microsoft;

        var profileId = profile.ProfileId;
        ModBase.RunInNewThread(() =>
        {
            var view = _BuildSkinView(profile);
            ModBase.RunInUi(() =>
            {
                if (!string.Equals(ProfileService.Current?.ProfileId, profileId, StringComparison.Ordinal)) return;
                ImgSkin.Source = _LoadImage(view);
            });
        }, "Skin Library Preview");
    }

    private static string? _BuildSkinView(McProfile profile)
    {
        try
        {
            switch (profile.ProfileType)
            {
                case ProfileType.Microsoft:
                {
                    var url = ModSkin.McSkinGetAddress(profile.Uuid, "Ms");
                    return ModSkinLibrary.RenderFrontView(ModSkin.McSkinDownload(url), _Hash(url));
                }
                case ProfileType.Authlib:
                case ProfileType.YggdrasilConnect:
                {
                    var url = ModSkin.McSkinGetAddress(profile.Uuid, "Auth");
                    return ModSkinLibrary.RenderFrontView(ModSkin.McSkinDownload(url), _Hash(url));
                }
                default:
                {
                    var uuid = string.IsNullOrWhiteSpace(profile.Uuid)
                        ? ProfileUi.GetOfflineUuid(profile.UserName)
                        : profile.Uuid;
                    var sex = ModSkin.McSkinSex(uuid);
                    var uri = new Uri(ModBase.pathImage + "Skins/" + sex + ".png");
                    using var stream = Application.GetResourceStream(uri)?.Stream;
                    if (stream is null) return null;
                    using var bitmap = new System.Drawing.Bitmap(stream);
                    return ModSkinLibrary.RenderFrontView(bitmap, "offline_" + sex);
                }
            }
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[SkinLibrary] 读取当前皮肤失败", ModBase.LogLevel.Debug);
            return null;
        }
    }

    private void BtnChangeSkin_Click(object sender, MouseButtonEventArgs e)
    {
        var profile = ProfileService.Current;
        if (profile is null) return;
        if (profile.ProfileType != ProfileType.Microsoft)
        {
            HintService.Hint(Lang.Text("Tools.Skin.Unsupported"), HintType.Warning);
            return;
        }

        ProfileUi.ChangeSkinMs();
    }

    private void BtnOpenFolder_Click(object sender, MouseButtonEventArgs e)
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

    private void BtnRefresh_Click(object sender, MouseButtonEventArgs e)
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
        var preview = ModSkinLibrary.RenderFrontView(item.FilePath, "lib_" + _Hash(item.FilePath));
        var previewImage = new Image
        {
            Source = _LoadImage(preview),
            Stretch = System.Windows.Media.Stretch.Uniform,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(previewImage, BitmapScalingMode.NearestNeighbor);
        panel.Children.Add(new Border
        {
            Width = 64,
            Height = 128,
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
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = item.Name + (item.IsSlim ? "  (Alex)" : "  (Steve)")
        });
        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var apply = new MyButton { Text = Lang.Text("Tools.Skin.Library.Apply"), MinWidth = 56, Margin = new Thickness(0, 0, 6, 0) };
        apply.Click += (_, _) =>
        {
            if (ProfileService.Current is not { } profile)
            {
                HintService.Hint(Lang.Text("Tools.Skin.NoProfile"), HintType.Warning);
                return;
            }

            ModSkinLibrary.ApplyToProfile(profile, item);
        };
        var delete = new MyButton
        {
            Text = Lang.Text("Tools.Skin.Library.Delete"), MinWidth = 56, ColorType = MyButton.ColorState.Red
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

    private void BtnImport_Click(object sender, MouseButtonEventArgs e)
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
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = cape.Name
        });
        if (cape.IsActive)
            panel.Children.Add(new TextBlock
            {
                Text = Lang.Text("Tools.Skin.Capes.Current"),
                FontSize = 11,
                Opacity = 0.7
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
            Margin = new Thickness(0, 6, 0, 0)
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
