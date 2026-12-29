namespace Idp.Core.Grid;

/// <summary>One filled cell. Canonical is set for real numbers and dates, so they never pass through text parsing.</summary>
public sealed record GridCell(int Row, int Column, string Text, string? Canonical = null);

/// <summary>Common form of worksheets, CSV files and Word documents.</summary>
public sealed record GridSheet(string Name, bool Hidden, IReadOnlyList<GridCell> Cells);

public sealed record DrawnCell(int X, int Y, int W, int H, string Text, bool Right);

public sealed record GridPicture(int Width, int Height, IReadOnlyList<DrawnCell> Cells);
