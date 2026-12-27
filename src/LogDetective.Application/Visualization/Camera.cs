namespace LogDetective.Application.Visualization;

/// <summary>A point on the screen. A larger depth is farther away.</summary>
public readonly record struct ProjectedPoint(double X, double Y, double Depth, double Scale);

/// <summary>
/// Turns a scene around its centre and projects it with perspective. Plain arithmetic, so the 3D views need no graphics
/// card and can be tested; with a yaw and pitch of zero it shows the flat picture.
/// </summary>
/// <param name="Yaw">Rotation around the vertical axis, in radians.</param>
/// <param name="Pitch">Tilt towards the viewer, in radians.</param>
public readonly record struct Camera(double Yaw, double Pitch, double Zoom, double PanX, double PanY)
{
    private const double Distance = 3.2;

    public static readonly Camera Flat = new(0, 0, 1, 0, 0);

    public static readonly Camera Default3D = new(-0.55, 0.55, 1, 0, 0);

    /// <param name="point">Coordinates of about -0.5 to 0.5; Y points down as on the screen.</param>
    /// <param name="size">Pixels of one unit at the centre.</param>
    public ProjectedPoint Project(GraphPoint point, double centerX, double centerY, double size)
    {
        var (sy, cy) = Math.SinCos(Yaw);
        var (sp, cp) = Math.SinCos(Pitch);
        var x = (point.X * cy) + (point.Z * sy);
        var z = (point.Z * cy) - (point.X * sy);
        var y = (point.Y * cp) - (z * sp);
        var depth = (point.Y * sp) + (z * cp);
        var scale = Yaw == 0 && Pitch == 0 ? 1 : Distance / Math.Max(0.5, Distance + depth);
        return new ProjectedPoint(centerX + PanX + (x * size * Zoom * scale), centerY + PanY + (y * size * Zoom * scale), depth, scale * Zoom);
    }

    public Camera Rotate(double yaw, double pitch) => this with { Yaw = Yaw + yaw, Pitch = Math.Clamp(Pitch + pitch, -1.45, 1.45) };

    /// <summary>Changes the zoom so that the point under the cursor stays where it is.</summary>
    /// <param name="offsetX">Distance of the cursor from the centre of the view.</param>
    public Camera ZoomAt(double factor, double offsetX, double offsetY)
    {
        var zoom = Math.Clamp(Zoom * factor, 0.2, 12);
        var applied = zoom / Zoom;
        return this with { Zoom = zoom, PanX = offsetX - ((offsetX - PanX) * applied), PanY = offsetY - ((offsetY - PanY) * applied) };
    }
}
