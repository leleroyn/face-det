using OpenCvSharp;

namespace FaceDet;

public sealed class FaceBox
{
    public float X1 { get; init; }
    public float Y1 { get; init; }
    public float X2 { get; init; }
    public float Y2 { get; init; }
    public float Score { get; init; }
    public Point2f[] Landmarks { get; init; } = Array.Empty<Point2f>();

    public Rect ToRect() => new(
        (int)Math.Floor(X1),
        (int)Math.Floor(Y1),
        (int)Math.Ceiling(X2 - X1),
        (int)Math.Ceiling(Y2 - Y1));
}
