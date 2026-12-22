namespace Cutout3D.Models;

public record Point2D(double X, double Y);

public record Bounds2D(double MinX, double MinY, double MaxX, double MaxY)
{
    public double Width => MaxX - MinX;
    public double Height => MaxY - MinY;
}

public class DetectOptions
{
    public int WhiteThreshold { get; set; } = 215;
    public bool AutoBridgeGap { get; set; } = true;
    public double BridgeGapMm { get; set; } = 0.7;
    public double MinAreaMm2 { get; set; } = 100.0;
    public int SmoothIterations { get; set; } = 2;
    public double SimplifyToleranceMm { get; set; } = 0.20;
    public double PageMarginMm { get; set; } = 10.0;
    public double PaperWidthMm { get; set; } = 210.0;
    public double PaperHeightMm { get; set; } = 297.0;
    public double DefaultEyeletHoleMm { get; set; } = 3.2;
    public double DefaultEyeletWallMm { get; set; } = 2.0;
    public bool DefaultEyeletEnabled { get; set; } = false;
}

public class EyeletConfig
{
    public bool Enabled { get; set; } = false;
    /// <summary>Center X of the eyelet hole in A4 page mm coordinates.</summary>
    public double X { get; set; }
    /// <summary>Center Y of the eyelet hole in A4 page mm coordinates (0 = top of page).</summary>
    public double Y { get; set; }
    /// <summary>Inner hole diameter in mm.</summary>
    public double HoleDiameterMm { get; set; } = 3.2;
    /// <summary>Ring wall thickness around the hole in mm.</summary>
    public double WallThicknessMm { get; set; } = 2.0;
}

public class CutoutShape
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>Outer contour in A4 page millimeter coordinates (origin = top-left of A4 sheet).</summary>
    public List<Point2D> PolygonMm { get; set; } = new();
    public Bounds2D BoundsMm { get; set; } = new(0, 0, 0, 0);
    public double AreaMm2 { get; set; }
    public EyeletConfig Eyelet { get; set; } = new();
}

public class ImageLayoutInfo
{
    public int ImageWidthPx { get; set; }
    public int ImageHeightPx { get; set; }
    public double PaperWidthMm { get; set; } = 210.0;
    public double PaperHeightMm { get; set; } = 297.0;
    public double ImageOffsetXMm { get; set; }
    public double ImageOffsetYMm { get; set; }
    public double ImageWidthMm { get; set; }
    public double ImageHeightMm { get; set; }
    public double MmPerPixel { get; set; }
}

public class DetectResult
{
    public string SessionId { get; set; } = "";
    public ImageLayoutInfo Layout { get; set; } = new();
    public List<CutoutShape> Cutouts { get; set; } = new();
}

public class CutoutOverride
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public bool Enabled { get; set; } = true;
    public EyeletConfig? Eyelet { get; set; }
}

public class Export3DRequest
{
    public string SessionId { get; set; } = "";
    public double ScalePercent { get; set; } = 100.0;
    public double ThicknessMm { get; set; } = 0.4;
    public double GlueMarginMm { get; set; } = 0.3;
    public double BevelMm { get; set; } = 0.0;
    public double PlateWidthMm { get; set; } = 256.0;
    public double PlateDepthMm { get; set; } = 256.0;
    public double PartSpacingMm { get; set; } = 4.0;
    public bool AutoPack { get; set; } = true;
    public List<CutoutOverride> Cutouts { get; set; } = new();
}

public class ExportPdfRequest
{
    public string SessionId { get; set; } = "";
    public double ScalePercent { get; set; } = 100.0;
    public bool DrawCutoutOutlines { get; set; } = false;
    public bool DrawVerificationRuler { get; set; } = true;
    public CalibrationProfile? Calibration { get; set; }
    public List<CutoutOverride>? Cutouts { get; set; }
}

public class CalibrationProfile
{
    public double TargetSizeMm { get; set; } = 150.0;
    public double Measured2dXMm { get; set; } = 150.0;
    public double Measured2dYMm { get; set; } = 150.0;
    public double Measured3dXMm { get; set; } = 150.0;
    public double Measured3dYMm { get; set; } = 150.0;

    /// <summary>Multiplier applied to the 2D PDF X axis so physical 2D matches physical 3D.</summary>
    public double PdfScaleX => Measured2dXMm > 10 ? Measured3dXMm / Measured2dXMm : 1.0;

    /// <summary>Multiplier applied to the 2D PDF Y axis so physical 2D matches physical 3D.</summary>
    public double PdfScaleY => Measured2dYMm > 10 ? Measured3dYMm / Measured2dYMm : 1.0;
}
