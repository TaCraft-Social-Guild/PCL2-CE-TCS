using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Input;
using PCL.Core.App.Localization;
using PCL.Core.UI;

namespace PCL;

/// <summary>TCS 定制：工具 → 投影预览。快速预览并修改投影文件（.litematic / .schem / .nbt）。</summary>
public partial class PageToolsSchematic
{
    private SchematicData? _data;
    private readonly Stack<SchematicData> _undo = new();
    private string? _selectedId;
    private string? _targetState;

    public PageToolsSchematic()
    {
        InitializeComponent();
        Loaded += (_, _) => _RefreshAll();
    }

    #region 打开 / 刷新

    private void BtnOpen_Click(object sender, ModBase.RouteEventArgs e)
    {
        var path = SystemDialogs.SelectFile(ModSchematic.FileFilter, Lang.Text("Tools.Schematic.Open.Title"));
        if (string.IsNullOrEmpty(path)) return;
        LoadFile(path);
    }

    public void LoadFile(string path)
    {
        try
        {
            var data = ModSchematic.Load(path);
            _data = data;
            _undo.Clear();
            _selectedId = null;
            _targetState = null;
            LabTarget.Text = Lang.Text("Tools.Schematic.Target.None");
            if (string.IsNullOrWhiteSpace(LabTarget.Text)) LabTarget.Text = "未选择方块";
            _RefreshAll();
            HintService.Hint(Lang.Text("Tools.Schematic.Load.Done", Path.GetFileName(path)), HintType.Success);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Schematic] 打开投影失败", ModBase.LogLevel.Hint,
                userSummary: Lang.Text("Tools.Schematic.Load.Failed", ex.Message));
        }
    }

    private void _RefreshAll()
    {
        var data = _data;
        if (data is null)
        {
            Viewer.Clear();
            PanMaterials.Children.Clear();
            LabFile.Text = "";
            LabInfo.Text = "";
            LabAuthor.Text = "";
            LabDescription.Text = "";
            LabSelected.Text = "";
            LabNoPreview.Visibility = Visibility.Visible;
            LabEmpty.Visibility = Visibility.Visible;
            PanMaterialScroll.Visibility = Visibility.Collapsed;
            BtnSaveAs.IsEnabled = false;
            BtnUndo.IsEnabled = false;
            BtnRevert.IsEnabled = false;
            return;
        }

        Viewer.SetSchematic(data);
        _RefreshInfo();
        _RebuildMaterials();
        _UpdateSelected();

        LabFile.Text = Lang.Text("Tools.Schematic.File.Opened", data.FilePath);
        LabNoPreview.Visibility = Visibility.Collapsed;
        PanMaterialScroll.Visibility = Visibility.Visible;
        BtnSaveAs.IsEnabled = true;
        BtnRevert.IsEnabled = true;
        BtnUndo.IsEnabled = _undo.Count > 0;
    }

    private void _RefreshInfo()
    {
        if (_data is null) return;
        var data = _data;
        var materials = ModSchematic.GetMaterials(data);
        LabInfo.Text = Lang.Text("Tools.Schematic.Info", _FormatName(data.Format), data.SizeX, data.SizeY, data.SizeZ,
            ModSchematic.CountNonAir(data).ToString("N0"), materials.Count);
        LabAuthor.Text = string.IsNullOrWhiteSpace(data.Author)
            ? ""
            : Lang.Text("Tools.Schematic.Info.Author", data.Author);
        LabDescription.Text = string.IsNullOrWhiteSpace(data.Description)
            ? ""
            : Lang.Text("Tools.Schematic.Info.Description", data.Description);
    }

    private static string _FormatName(string format) => format switch
    {
        ModSchematic.FormatLitematic => "Litematica (.litematic)",
        ModSchematic.FormatSchem => "Sponge (.schem)",
        ModSchematic.FormatStructure => "结构文件 (.nbt)",
        _ => format
    };

    #endregion

    #region 材料与编辑

    private void _RebuildMaterials()
    {
        PanMaterials.Children.Clear();
        if (_data is null) return;
        var materials = ModSchematic.GetMaterials(_data);
        foreach (var (id, count) in materials)
        {
            var displayName = ModSchematicTextures.GetBlockDisplayName(id);
            var iconPath = ModSchematicTextures.GetBlockIconFile(id);
            var item = new MyListItem
            {
                Title = displayName,
                Info = Lang.Text("Tools.Schematic.Count", count.ToString("N0")),
                Type = MyListItem.CheckType.RadioBox,
                Logo = iconPath ?? "",
                SvgIcon = iconPath is null ? "lucide/box" : "",
                tag = id,
                Margin = new Thickness(0, 0, 0, 4)
            };
            if (string.Equals(_selectedId, id, StringComparison.OrdinalIgnoreCase))
                item.SetChecked(true, false, false);
            item.Click += (_, _) => _SelectMaterial(id);
            PanMaterials.Children.Add(item);
        }
        LabEmpty.Visibility = Visibility.Collapsed;
    }

    private void _SelectMaterial(string id)
    {
        _selectedId = id;
        _UpdateSelected();
    }

    private void _UpdateSelected()
    {
        if (_data is null || string.IsNullOrWhiteSpace(_selectedId))
        {
            LabSelected.Text = "";
            return;
        }
        LabSelected.Text = Lang.Text("Tools.Schematic.Selected", ModSchematicTextures.GetBlockDisplayName(_selectedId));
    }

    private void BtnPickTarget_Click(object sender, EventArgs e)
    {
        var dialog = new WindowSchematicPicker { Owner = Window.GetWindow(this) };
        var ok = dialog.ShowDialog();
        if (ok != true || string.IsNullOrWhiteSpace(dialog.SelectedId)) return;
        if (!ModSchematic.TryNormalizeState(dialog.SelectedId, out var state)) return;
        _targetState = state;
        LabTarget.Text = ModSchematicTextures.GetBlockDisplayName(state);
    }

    private void BtnReplace_Click(object sender, EventArgs e)
    {
        if (_data is null)
        {
            HintService.Hint(Lang.Text("Tools.Schematic.NoFile"), HintType.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(_selectedId))
        {
            HintService.Hint(Lang.Text("Tools.Schematic.NoSelection"), HintType.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(_targetState))
        {
            HintService.Hint(Lang.Text("Tools.Schematic.NoTarget"), HintType.Warning);
            return;
        }

        var from = _selectedId;
        var state = _targetState;
        var snapshot = ModSchematic.Clone(_data);
        var count = ModSchematic.ReplaceBaseId(_data, from, state);
        if (count <= 0)
        {
            HintService.Hint(Lang.Text("Tools.Schematic.Replace.None"), HintType.Warning);
            return;
        }
        _selectedId = ModSchematic.GetBaseId(state);
        _undo.Push(snapshot);
        _RefreshAll();
        HintService.Hint(
            Lang.Text("Tools.Schematic.Replace.Done", count, ModSchematicTextures.GetBlockDisplayName(from),
                ModSchematicTextures.GetBlockDisplayName(state)),
            HintType.Success);
    }

    private void BtnUndo_Click(object sender, ModBase.RouteEventArgs e)
    {
        if (_data is null || _undo.Count == 0)
        {
            HintService.Hint(Lang.Text("Tools.Schematic.Undo.Empty"), HintType.Info);
            return;
        }
        _data = _undo.Pop();
        _RefreshAll();
        HintService.Hint(Lang.Text("Tools.Schematic.Undo.Done"), HintType.Success);
    }

    private void BtnRevert_Click(object sender, ModBase.RouteEventArgs e)
    {
        if (_data is null) return;
        try
        {
            _data = ModSchematic.Load(_data.FilePath);
            _undo.Clear();
            _selectedId = null;
            _RefreshAll();
            HintService.Hint(Lang.Text("Tools.Schematic.Revert.Done"), HintType.Success);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Schematic] 还原投影失败", ModBase.LogLevel.Hint,
                userSummary: Lang.Text("Tools.Schematic.Load.Failed", ex.Message));
        }
    }

    #endregion

    #region 另存为

    private void BtnSaveAs_Click(object sender, ModBase.RouteEventArgs e)
    {
        if (_data is null)
        {
            HintService.Hint(Lang.Text("Tools.Schematic.NoFile"), HintType.Warning);
            return;
        }

        var defaultName = Path.GetFileNameWithoutExtension(_data.FilePath) + "_edited";
        const string filter = "Litematica 投影 (*.litematic)|*.litematic|Sponge 投影 (*.schem)|*.schem";
        var folder = Path.GetDirectoryName(_data.FilePath) ?? "";
        var path = SystemDialogs.SelectSaveFile(Lang.Text("Tools.Schematic.SaveAs.Title"), defaultName + ".litematic",
            filter, folder);
        if (string.IsNullOrEmpty(path)) return;

        try
        {
            ModSchematic.Save(_data, path);
            _data.FilePath = path;
            var ext = Path.GetExtension(path).ToLowerInvariant();
            _data.Format = ext == ".schem" ? ModSchematic.FormatSchem : ModSchematic.FormatLitematic;
            _RefreshAll();
            HintService.Hint(Lang.Text("Tools.Schematic.Save.Done", path), HintType.Success);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Schematic] 保存投影失败", ModBase.LogLevel.Hint,
                userSummary: Lang.Text("Tools.Schematic.Save.Failed", ex.Message));
        }
    }

    #endregion
}
