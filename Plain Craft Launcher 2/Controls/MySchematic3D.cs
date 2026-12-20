using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace PCL;

/// <summary>
///     TCS 定制：投影预览的 3D 预览控件。
///     按 Minecraft 方块模型（blockstates / models）拼出楼梯、活板门等形状并贴图；
///     找不到模型的方块退回成完整方块。按住左键拖动旋转，滚轮缩放。
/// </summary>
public class MySchematic3D : FrameworkElement
{
    private readonly Viewport3D _viewport = new();
    private readonly Model3DGroup _modelGroup = new();
    private readonly AxisAngleRotation3D _yawRotation = new(new Vector3D(0, 1, 0), -32);
    private readonly AxisAngleRotation3D _pitchRotation = new(new Vector3D(1, 0, 0), 24);

    private readonly PerspectiveCamera _camera = new()
    {
        FieldOfView = 38,
        UpDirection = new Vector3D(0, 1, 0),
        LookDirection = new Vector3D(0, 0, -1)
    };

    private double _baseDistance = 60;
    private double _distance = 60;
    private Point _lastPoint;
    private bool _isDragging;
    private bool _hasData;

    public MySchematic3D()
    {
        ClipToBounds = true;
        _viewport.Camera = _camera;
        var transforms = new Transform3DGroup();
        transforms.Children.Add(new RotateTransform3D(_yawRotation));
        transforms.Children.Add(new RotateTransform3D(_pitchRotation));
        _viewport.Children.Add(new ModelVisual3D { Content = _modelGroup, Transform = transforms });
        AddVisualChild(_viewport);

        MouseLeftButtonDown += (_, e) =>
        {
            if (!_hasData) return;
            _isDragging = true;
            _lastPoint = e.GetPosition(this);
            CaptureMouse();
            Cursor = Cursors.SizeAll;
            e.Handled = true;
        };
        MouseMove += (_, e) =>
        {
            if (!_isDragging) return;
            var point = e.GetPosition(this);
            _yawRotation.Angle += (point.X - _lastPoint.X) * 0.5;
            _pitchRotation.Angle = Math.Clamp(_pitchRotation.Angle - (point.Y - _lastPoint.Y) * 0.4, -85, 85);
            _lastPoint = point;
        };
        MouseLeftButtonUp += (_, _) => _EndDrag();
        MouseLeave += (_, _) => _EndDrag();
        MouseWheel += (_, e) =>
        {
            if (!_hasData) return;
            _distance = Math.Clamp(_distance * (e.Delta > 0 ? 0.88 : 1.14), _baseDistance * 0.35, _baseDistance * 3);
            UpdateCamera();
            e.Handled = true;
        };
    }

    private void _EndDrag()
    {
        if (!_isDragging) return;
        _isDragging = false;
        ReleaseMouseCapture();
        Cursor = Cursors.Arrow;
    }

    private void UpdateCamera()
    {
        _camera.Position = new Point3D(0, 0, _distance);
        _camera.NearPlaneDistance = Math.Max(0.01, _distance * 0.05);
        _camera.FarPlaneDistance = _distance * 4;
    }

    /// <summary>显示 / 刷新一个投影。传 null 清空。</summary>
    public void SetSchematic(SchematicData? data)
    {
        _modelGroup.Children.Clear();
        _hasData = false;
        if (data is null || data.Volume <= 0 || data.Palette.Count == 0) return;

        var sx = data.SizeX;
        var sy = data.SizeY;
        var sz = data.SizeZ;
        var layer = sx * sz;
        var blocks = data.Blocks;
        var palette = data.Palette;
        var paletteCount = palette.Count;

        var air = new bool[paletteCount];
        for (var i = 0; i < paletteCount; i++) air[i] = ModSchematic.IsAir(palette[i]);

        // ---- 贴图键 & 每个调色板项的局部几何 ----
        var keyMap = new Dictionary<string, int>(StringComparer.Ordinal);
        var keyTextures = new List<string?>();
        var keyTints = new List<bool>();
        var keyColors = new List<Color>();

        int KeyFor(string? tex, bool tint, Color fallback)
        {
            var k = tex is null ? "\u0001" + fallback : tex + (tint ? "|t" : "");
            if (keyMap.TryGetValue(k, out var found)) return found;
            var id = keyTextures.Count;
            keyMap[k] = id;
            keyTextures.Add(tex);
            keyTints.Add(tint);
            keyColors.Add(fallback);
            return id;
        }

        var localQuads = new List<(int Key, double[] P, double[] Uv, double Nx, double Ny, double Nz)>[paletteCount];

        void AddCube(List<(int Key, double[] P, double[] Uv, double Nx, double Ny, double Nz)> list,
            int kTop, int kSide, int kBottom)
        {
            void Add(int key, double ox, double oy, double oz, double ux, double uy, double uz, double vx,
                double vy, double vz, double nx, double ny, double nz, double[] uv)
            {
                var p = new[]
                {
                    ox, oy, oz,
                    ox + ux, oy + uy, oz + uz,
                    ox + ux + vx, oy + uy + vy, oz + uz + vz,
                    ox + vx, oy + vy, oz + vz
                };
                list.Add((key, p, uv, nx, ny, nz));
            }

            Add(kTop, 0, 1, 0, 0, 0, 1, 1, 0, 0, 0, 1, 0, new double[] { 0, 0, 0, 1, 1, 1, 1, 0 });
            Add(kBottom, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, -1, 0, new double[] { 0, 0, 1, 0, 1, 1, 0, 1 });
            Add(kSide, 1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 0, 0, new double[] { 0, 1, 0, 0, 1, 0, 1, 1 });
            Add(kSide, 0, 0, 0, 0, 0, 1, 0, 1, 0, -1, 0, 0, new double[] { 0, 1, 1, 1, 1, 0, 0, 0 });
            Add(kSide, 0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 1, new double[] { 0, 1, 0, 0, 1, 0, 1, 1 });
            Add(kSide, 0, 0, 0, 0, 1, 0, 1, 0, 0, 0, 0, -1, new double[] { 0, 1, 0, 0, 1, 0, 1, 1 });
        }

        for (var i = 0; i < paletteCount; i++)
        {
            if (air[i]) continue;
            var list = new List<(int Key, double[] P, double[] Uv, double Nx, double Ny, double Nz)>();
            var geo = ModSchematicTextures.GetGeometry(palette[i]);
            if (geo is { Count: > 0 })
            {
                foreach (var q in geo) list.Add((KeyFor(q.Texture, q.Tint, default), q.P, q.Uv, q.Nx, q.Ny, q.Nz));
            }
            else
            {
                var ft = ModSchematicTextures.GetFaceTextures(palette[i]);
                var color = ModSchematic.GetColor(palette[i]);
                AddCube(list, KeyFor(ft.Top, false, color), KeyFor(ft.Side, false, color), KeyFor(ft.Bottom, false, color));
            }
            localQuads[i] = list;
        }

        // ---- 贴图图集：每个 key 一个 16×16 的贴图块 ----
        const int tilePx = 16;
        const int atlasCols = 64;
        var keyCount = keyTextures.Count;
        var atlasRows = (keyCount + atlasCols - 1) / atlasCols;
        var atlasW = atlasCols * tilePx;
        var atlasH = atlasRows * tilePx;
        var pixels = new byte[atlasW * atlasH * 4];

        for (var k = 0; k < keyCount; k++)
        {
            var ox = k % atlasCols * tilePx;
            var oy = k / atlasCols * tilePx;
            var tex = ModSchematicTextures.GetTilePixels(keyTextures[k]);
            var tint = keyTints[k];
            var color = keyColors[k];
            for (var y = 0; y < tilePx; y++)
            for (var x = 0; x < tilePx; x++)
            {
                var dst = ((oy + y) * atlasW + ox + x) * 4;
                if (tex is not null)
                {
                    var src = (y * tilePx + x) * 4;
                    var r = tex[src + 2];
                    var g = tex[src + 1];
                    var b = tex[src];
                    if (tint)
                    {
                        r = (byte)Math.Min(255, r * 0.72);
                        g = (byte)Math.Min(255, g * 0.9);
                        b = (byte)Math.Min(255, b * 0.55);
                    }
                    pixels[dst] = b;
                    pixels[dst + 1] = g;
                    pixels[dst + 2] = r;
                    pixels[dst + 3] = 255;
                }
                else
                {
                    pixels[dst] = color.B;
                    pixels[dst + 1] = color.G;
                    pixels[dst + 2] = color.R;
                    pixels[dst + 3] = 255;
                }
            }
        }

        var bitmap = BitmapSource.Create(atlasW, atlasH, 96, 96, PixelFormats.Bgra32, null, pixels, atlasW * 4);
        bitmap.Freeze();
        var image = new Image { Source = bitmap };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        var brush = new VisualBrush(image) { ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
        var material = new DiffuseMaterial(brush);

        // ---- 用方块几何拼出整个模型 ----
        var positions = new List<Point3D>();
        var normals = new List<Vector3D>();
        var uvs = new List<Point>();
        var indices = new List<int>();
        var cx = sx / 2.0;
        var cy = sy / 2.0;
        var cz = sz / 2.0;

        for (var i = 0; i < blocks.Length; i++)
        {
            var pid = blocks[i];
            if (pid < 0 || pid >= paletteCount || air[pid]) continue;
            var qs = localQuads[pid];
            if (qs is null || qs.Count == 0) continue;
            var x = i % sx;
            var z = i / sx % sz;
            var y = i / layer;

            foreach (var q in qs)
            {
                var col = q.Key % atlasCols;
                var row = q.Key / atlasCols;
                var tu0 = (col * tilePx + 0.25) / atlasW;
                var tu1 = (col * tilePx + tilePx - 0.25) / atlasW;
                var tv0 = (row * tilePx + 0.25) / atlasH;
                var tv1 = (row * tilePx + tilePx - 0.25) / atlasH;

                var index = positions.Count;
                for (var v = 0; v < 4; v++)
                {
                    positions.Add(new Point3D(
                        x + q.P[v * 3] - cx,
                        y + q.P[v * 3 + 1] - cy,
                        z + q.P[v * 3 + 2] - cz));
                    uvs.Add(new Point(
                        tu0 + q.Uv[v * 2] * (tu1 - tu0),
                        tv0 + q.Uv[v * 2 + 1] * (tv1 - tv0)));
                    normals.Add(new Vector3D(q.Nx, q.Ny, q.Nz));
                }
                indices.Add(index);
                indices.Add(index + 1);
                indices.Add(index + 2);
                indices.Add(index);
                indices.Add(index + 2);
                indices.Add(index + 3);
            }
        }

        if (positions.Count == 0) return;

        var mesh = new MeshGeometry3D
        {
            Positions = new Point3DCollection(positions),
            TriangleIndices = new Int32Collection(indices),
            Normals = new Vector3DCollection(normals),
            TextureCoordinates = new PointCollection(uvs)
        };
        mesh.Freeze();
        var model = new GeometryModel3D(mesh, material) { BackMaterial = material };
        _modelGroup.Children.Add(new AmbientLight(Color.FromRgb(0x9A, 0x9A, 0x9A)));
        _modelGroup.Children.Add(new DirectionalLight(Color.FromRgb(0x90, 0x90, 0x90), new Vector3D(0.35, -1, -0.6)));
        _modelGroup.Children.Add(model);

        _yawRotation.Angle = -32;
        _pitchRotation.Angle = 24;
        var radius = Math.Sqrt((double)sx * sx + (double)sy * sy + (double)sz * sz) / 2;
        _baseDistance = radius / Math.Tan(38 * Math.PI / 360) * 1.05;
        _distance = _baseDistance;
        UpdateCamera();
        _hasData = true;
    }

    public void Clear() => SetSchematic(null);

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) => _viewport;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 500 : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? 360 : availableSize.Height;
        _viewport.Measure(new Size(width, height));
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _viewport.Arrange(new Rect(finalSize));
        return finalSize;
    }
}
