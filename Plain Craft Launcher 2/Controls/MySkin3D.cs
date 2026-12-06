// 3D 皮肤预览控件。
// 思路参考 MIT 许可的 WPF-Minecraft-Skin-Viewer（https://github.com/mokkignomov-design/WPF-Minecraft-Skin-Viewer，
// Copyright (c) 2026 Jeims Fuger）：用 WPF 自带的 Viewport3D 拼出方块模型、外层皮肤用 inflation 叠加；
// 这里是按启动器需要重写的版本（自动旋转可关、支持 64x32 老皮肤、简繁中文提示）。
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace PCL;

/// <summary>
///     3D 皮肤预览：按住鼠标左键拖动可以旋转查看各个面。
/// </summary>
public class MySkin3D : FrameworkElement
{
    private readonly Viewport3D _viewport = new();
    private readonly Model3DGroup _modelGroup = new();
    private readonly RotateTransform3D _yawTransform;
    private readonly RotateTransform3D _pitchTransform;
    private readonly DispatcherTimer _timer;
    private double _yaw = 0;
    private double _pitch = 0;
    private double _idleSeconds;
    private bool _isDragging;
    private Point _lastPoint;

    public MySkin3D()
    {
        ClipToBounds = true;
        _viewport.Camera = new PerspectiveCamera(new Point3D(0, -2, 52), new Vector3D(0, 0, -1),
            new Vector3D(0, 1, 0), 38);
        RenderOptions.SetBitmapScalingMode(_viewport, BitmapScalingMode.NearestNeighbor);

        _yawTransform = new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 1, 0), _yaw));
        _pitchTransform = new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(1, 0, 0), _pitch));
        var transforms = new Transform3DGroup();
        transforms.Children.Add(_yawTransform);
        transforms.Children.Add(_pitchTransform);
        var visual = new ModelVisual3D { Content = _modelGroup, Transform = transforms };
        _viewport.Children.Add(visual);
        AddVisualChild(_viewport);

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(40) };
        _timer.Tick += (_, _) =>
        {
            if (!AutoRotate || _isDragging || !IsVisible) return;
            _idleSeconds += 0.04;
            if (_idleSeconds < 3) return;
            _yaw += 0.6;
            _UpdateRotation();
        };

        MouseLeftButtonDown += (_, e) =>
        {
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
            _yaw += (point.X - _lastPoint.X) * 0.55;
            _pitch = Math.Clamp(_pitch - (point.Y - _lastPoint.Y) * 0.45, -40, 40);
            _lastPoint = point;
            _idleSeconds = 0;
            _UpdateRotation();
        };
        MouseLeftButtonUp += (_, _) => _EndDrag();
        MouseLeave += (_, _) => _EndDrag();
        Loaded += (_, _) => _timer.Start();
        Unloaded += (_, _) => _timer.Stop();
    }

    public static readonly DependencyProperty SkinSourceProperty = DependencyProperty.Register(
        nameof(SkinSource), typeof(BitmapSource), typeof(MySkin3D),
        new PropertyMetadata(null, (d, _) => ((MySkin3D)d).UpdateModel()));

    /// <summary>皮肤贴图，需要是 64x64 或 64x32 的 PNG 位图。</summary>
    public BitmapSource? SkinSource
    {
        get => (BitmapSource?)GetValue(SkinSourceProperty);
        set => SetValue(SkinSourceProperty, value);
    }

    public static readonly DependencyProperty AutoRotateProperty = DependencyProperty.Register(
        nameof(AutoRotate), typeof(bool), typeof(MySkin3D), new PropertyMetadata(true));

    /// <summary>空闲时是否自动缓慢旋转。</summary>
    public bool AutoRotate
    {
        get => (bool)GetValue(AutoRotateProperty);
        set => SetValue(AutoRotateProperty, value);
    }

    public static readonly DependencyProperty SlimProperty = DependencyProperty.Register(
        nameof(Slim), typeof(bool?), typeof(MySkin3D),
        new PropertyMetadata(null, (d, _) => ((MySkin3D)d).UpdateModel()));

    /// <summary>
    ///     皮肤模型：<c>true</c> 为 Alex（细手臂），<c>false</c> 为 Steve，<c>null</c> 表示按贴图自动判断。
    ///     服务端（Mojang / 皮肤站）给了模型信息时以它为准，避免自动判断出错。
    /// </summary>
    public bool? Slim
    {
        get => (bool?)GetValue(SlimProperty);
        set => SetValue(SlimProperty, value);
    }

    public static readonly DependencyProperty YawProperty = DependencyProperty.Register(
        nameof(Yaw), typeof(double), typeof(MySkin3D), new PropertyMetadata(0d, (d, _) => ((MySkin3D)d).ApplyAngles()));

    /// <summary>初始水平旋转角度（度），拖动会在此基础上继续转。</summary>
    public double Yaw
    {
        get => (double)GetValue(YawProperty);
        set => SetValue(YawProperty, value);
    }

    public static readonly DependencyProperty PitchProperty = DependencyProperty.Register(
        nameof(Pitch), typeof(double), typeof(MySkin3D),
        new PropertyMetadata(0d, (d, _) => ((MySkin3D)d).ApplyAngles()));

    /// <summary>初始俯仰角度（度）。</summary>
    public double Pitch
    {
        get => (double)GetValue(PitchProperty);
        set => SetValue(PitchProperty, value);
    }

    private void ApplyAngles()
    {
        _yaw = Yaw;
        _pitch = Pitch;
        _UpdateRotation();
    }

    private void _EndDrag()
    {
        if (!_isDragging) return;
        _isDragging = false;
        _idleSeconds = 0;
        ReleaseMouseCapture();
        Cursor = Cursors.Arrow;
    }

    private void _UpdateRotation()
    {
        ((AxisAngleRotation3D)_yawTransform.Rotation).Angle = _yaw;
        ((AxisAngleRotation3D)_pitchTransform.Rotation).Angle = _pitch;
    }

    private void UpdateModel()
    {
        _modelGroup.Children.Clear();
        var source = SkinSource;
        if (source is null) return;

        var image = new Image { Source = source };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        var brush = new VisualBrush(image) { ViewportUnits = BrushMappingMode.Absolute };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.NearestNeighbor);
        var material = new DiffuseMaterial(brush);

        _modelGroup.Children.Add(new AmbientLight(Color.FromRgb(0x8C, 0x8C, 0x8C)));
        _modelGroup.Children.Add(new DirectionalLight(Color.FromRgb(0x74, 0x74, 0x74),
            new Vector3D(-0.45, -0.55, -1)));

        var baseMesh = new MeshGeometry3D();
        var overlayMesh = new MeshGeometry3D();
        var slim = Slim ?? _IsSlim(source);
        var legacy = source.PixelHeight < 64;

        // 头（8x8x8，中心 y = 10）
        _AddPart(baseMesh, source, 0, 10, 0, 8, 8, 8, 8, 8, 1.0, false);
        _AddPart(overlayMesh, source, 0, 10, 0, 8, 8, 8, 40, 8, 1.10, false);
        // 身体（8x12x4，中心 y = 0）
        _AddPart(baseMesh, source, 0, 0, 0, 8, 12, 4, 20, 20, 1.0, false);
        _AddPart(overlayMesh, source, 0, 0, 0, 8, 12, 4, 20, 36, 1.05, false);
        // 右臂
        _AddPart(baseMesh, source, -6, 0, 0, slim ? 3 : 4, 12, 4, 44, 20, 1.0, false,
            slim ? 0.5 : 0);
        _AddPart(overlayMesh, source, -6, 0, 0, slim ? 3 : 4, 12, 4, 44, 36, 1.07, false,
            slim ? 0.5 : 0);
        // 左臂（老皮肤没有独立左臂，用右臂镜像）
        _AddPart(baseMesh, source, 6, 0, 0, slim ? 3 : 4, 12, 4, legacy ? 44 : 36, legacy ? 20 : 52, 1.0,
            legacy, slim ? -0.5 : 0);
        _AddPart(overlayMesh, source, 6, 0, 0, slim ? 3 : 4, 12, 4, legacy ? 44 : 52, legacy ? 36 : 52, 1.07,
            legacy, slim ? -0.5 : 0);
        // 右腿
        _AddPart(baseMesh, source, -2, -12, 0, 4, 12, 4, 4, 20, 1.0, false);
        _AddPart(overlayMesh, source, -2, -12, 0, 4, 12, 4, 4, 36, 1.07, false);
        // 左腿
        _AddPart(baseMesh, source, 2, -12, 0, 4, 12, 4, legacy ? 4 : 20, legacy ? 20 : 52, 1.0, legacy);
        _AddPart(overlayMesh, source, 2, -12, 0, 4, 12, 4, legacy ? 4 : 4, legacy ? 36 : 52, 1.07, legacy);

        baseMesh.Freeze();
        overlayMesh.Freeze();
        _modelGroup.Children.Add(new GeometryModel3D(baseMesh, material) { BackMaterial = material });
        _modelGroup.Children.Add(new GeometryModel3D(overlayMesh, material) { BackMaterial = material });
    }

    private void _AddPart(MeshGeometry3D mesh, BitmapSource source, double x, double y, double z, double w, double h,
        double d, int u, int v, double inflation, bool mirrorU, double offsetX = 0)
    {
        _AddBox(mesh, source, x + offsetX, y, z, w, h, d, u, v, inflation, mirrorU);
    }

    private void _AddBox(MeshGeometry3D mesh, BitmapSource source, double x, double y, double z, double w, double h,
        double d, int u, int v, double inflation, bool mirrorU)
    {
        var hw = w / 2d * inflation;
        var hh = h / 2d * inflation;
        var hd = d / 2d * inflation;
        Point3D[] p =
        [
            new(x - hw, y + hh, z + hd), new(x + hw, y + hh, z + hd),
            new(x + hw, y - hh, z + hd), new(x - hw, y - hh, z + hd),
            new(x + hw, y + hh, z - hd), new(x - hw, y + hh, z - hd),
            new(x - hw, y - hh, z - hd), new(x + hw, y - hh, z - hd)
        ];

        double tw = source.PixelWidth, th = source.PixelHeight;
        const double inset = 0.001;

        void AddFace(Point3D p1, Point3D p2, Point3D p3, Point3D p4, double su, double sv, double sw, double sh,
            bool flipV = false)
        {
            var index = mesh.Positions.Count;
            mesh.Positions.Add(p1);
            mesh.Positions.Add(p2);
            mesh.Positions.Add(p3);
            mesh.Positions.Add(p4);

            var u1 = (su + inset) / tw;
            var u2 = (su + sw - inset) / tw;
            var v1 = (sv + inset) / th;
            var v2 = (sv + sh - inset) / th;
            var (left, right) = mirrorU ? (u2, u1) : (u1, u2);

            if (flipV)
            {
                mesh.TextureCoordinates.Add(new Point(left, v2));
                mesh.TextureCoordinates.Add(new Point(right, v2));
                mesh.TextureCoordinates.Add(new Point(right, v1));
                mesh.TextureCoordinates.Add(new Point(left, v1));
            }
            else
            {
                mesh.TextureCoordinates.Add(new Point(left, v1));
                mesh.TextureCoordinates.Add(new Point(right, v1));
                mesh.TextureCoordinates.Add(new Point(right, v2));
                mesh.TextureCoordinates.Add(new Point(left, v2));
            }

            mesh.TriangleIndices.Add(index);
            mesh.TriangleIndices.Add(index + 2);
            mesh.TriangleIndices.Add(index + 1);
            mesh.TriangleIndices.Add(index);
            mesh.TriangleIndices.Add(index + 3);
            mesh.TriangleIndices.Add(index + 2);
        }

        AddFace(p[0], p[1], p[2], p[3], u, v, w, h); // 前
        AddFace(p[1], p[4], p[7], p[2], u + w, v, d, h); // 右
        AddFace(p[4], p[5], p[6], p[7], u + w + d, v, w, h); // 后
        AddFace(p[5], p[0], p[3], p[6], u - d, v, d, h); // 左
        AddFace(p[5], p[4], p[1], p[0], u, v - d, w, d); // 顶
        AddFace(p[2], p[7], p[6], p[3], u + w, v - d, w, d, true); // 底
    }

    /// <summary>
    ///     贴图判断模型：Slim（Alex）皮肤在左臂外层区域 (42, 48) 这一列是透明的，
    ///     普通（Steve）皮肤那里有内容。服务端给了模型信息时不会走到这里。
    /// </summary>
    private static bool _IsSlim(BitmapSource source)
    {
        if (source.PixelWidth < 64 || source.PixelHeight < 64) return false;
        try
        {
            var cropped = new CroppedBitmap(source, new Int32Rect(42, 48, 1, 1));
            var pixel = new byte[4];
            cropped.CopyPixels(pixel, 4, 0);
            return pixel[3] < 128;
        }
        catch
        {
            return false;
        }
    }

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) => _viewport;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 220 : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? 320 : availableSize.Height;
        _viewport.Measure(new Size(width, height));
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _viewport.Arrange(new Rect(finalSize));
        return finalSize;
    }
}
