using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL.Core.App.Localization;

namespace PCL;

/// <summary>TCS 定制：投影预览的「选择物品」弹窗（按名称或 ID 搜索，点选一个方块）。</summary>
public sealed class WindowSchematicPicker : Window
{
    public string? SelectedId { get; private set; }

    private readonly TextBox _search = new();
    private readonly WrapPanel _panel = new();
    private readonly TextBlock _empty = new();
    private readonly TextBlock _count = new();
    private readonly List<(string Id, string Name)> _items = new();
    private bool _loaded;

    public WindowSchematicPicker()
    {
        Title = Lang.Text("Tools.Schematic.Picker.Title");
        Width = 660;
        Height = 640;
        MinWidth = 480;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0xF7, 0xF9, 0xFC));

        var root = new DockPanel { Margin = new Thickness(20, 14, 20, 14) };

        var header = new StackPanel();
        header.Children.Add(new TextBlock
        {
            Text = Lang.Text("Tools.Schematic.Picker.Title"),
            FontSize = 22,
            FontWeight = FontWeights.Bold
        });
        _search.Margin = new Thickness(0, 12, 0, 0);
        _search.Height = 34;
        _search.FontSize = 14;
        _search.Padding = new Thickness(8, 5, 8, 5);
        _search.TextChanged += (_, _) => _Filter();
        header.Children.Add(_search);
        header.Children.Add(new TextBlock
        {
            Text = Lang.Text("Tools.Schematic.Picker.Search"),
            FontSize = 12,
            Opacity = 0.55,
            Margin = new Thickness(2, 5, 0, 0)
        });
        _count.FontSize = 12;
        _count.Opacity = 0.55;
        _count.Margin = new Thickness(2, 4, 0, 0);
        header.Children.Add(_count);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        _empty.Text = Lang.Text("Tools.Schematic.Picker.Empty");
        _empty.Opacity = 0.6;
        _empty.Margin = new Thickness(4, 16, 0, 0);
        _empty.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_empty, Dock.Top);
        root.Children.Add(_empty);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 10, 0, 0)
        };
        scroll.Content = _panel;
        root.Children.Add(scroll);

        Content = root;
        Loaded += (_, _) =>
        {
            if (!_loaded)
            {
                _loaded = true;
                _LoadItems();
            }
            _Filter();
            _search.Focus();
        };
    }

    private void _LoadItems()
    {
        _items.Clear();
        try
        {
            foreach (var id in ModSchematicTextures.GetAllBlockIds())
                _items.Add((id, ModSchematicTextures.GetBlockDisplayName(id)));
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Schematic] 读取方块列表失败", ModBase.LogLevel.Debug);
        }
    }

    private void _Filter()
    {
        _panel.Children.Clear();
        var query = _search.Text.Trim();
        var shown = 0;
        foreach (var (id, name) in _items)
        {
            if (query.Length > 0 &&
                !name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !id.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;
            _panel.Children.Add(_BuildItem(id, name));
            shown++;
        }
        _count.Text = Lang.Text("Tools.Schematic.Picker.Count", shown, _items.Count);
        _empty.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private UIElement _BuildItem(string id, string name)
    {
        var shortId = id.StartsWith("minecraft:", StringComparison.OrdinalIgnoreCase) ? id["minecraft:".Length..] : id;

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(new Image
        {
            Source = _GetIcon(shortId),
            Width = 32,
            Height = 32,
            HorizontalAlignment = HorizontalAlignment.Center,
            SnapsToDevicePixels = true
        });
        stack.Children.Add(new TextBlock
        {
            Text = name,
            FontSize = 12,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 108,
            Margin = new Thickness(0, 4, 0, 0)
        });
        stack.Children.Add(new TextBlock
        {
            Text = shortId,
            FontSize = 10,
            Opacity = 0.55,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 108
        });

        var border = new Border
        {
            Width = 122,
            Padding = new Thickness(4, 8, 4, 8),
            Margin = new Thickness(3),
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Child = stack
        };
        border.MouseEnter += (_, _) => border.Background = new SolidColorBrush(Color.FromRgb(0xE3, 0xEB, 0xF5));
        border.MouseLeave += (_, _) => border.Background = Brushes.Transparent;
        border.MouseLeftButtonUp += (_, _) =>
        {
            SelectedId = id;
            DialogResult = true;
        };
        return border;
    }

    private static ImageSource? _GetIcon(string shortId) => ModSchematicTextures.GetBlockIconSource(shortId);
}
