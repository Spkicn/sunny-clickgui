namespace Sunny.ClickGui.Contracts;

public sealed class ParamDescriptor
{
    public string Id { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public ParamKind Kind { get; init; }

    // Float metadata
    public double Min { get; init; }
    public double Max { get; init; }
    public double Step { get; init; } = 0.05;
    public int Decimals { get; init; } = 2;

    // Enum / Multi metadata
    public IReadOnlyList<string> Options { get; init; } = Array.Empty<string>();

    // Input metadata
    public InputMode InputMode { get; init; } = InputMode.Text;
    public string Placeholder { get; init; } = string.Empty;

    // Group metadata
    public bool DefaultExpanded { get; init; }
    public bool Expanded { get; set; }
    public List<ParamDescriptor> Children { get; } = new();

    // Conditional visibility & binding
    public Func<bool>? VisibleWhen { get; set; }
    public Action<object?>? OnChangeCallback { get; set; }
    public ISettingRef? Setting { get; set; }

    public bool IsVisible()
    {
        if (VisibleWhen != null && !VisibleWhen())
        {
            return false;
        }
        if (Kind == ParamKind.Group)
        {
            return Children.Any(c => c.IsVisible());
        }
        return true;
    }

    public int VisibleChildCount()
        => Kind == ParamKind.Group ? Children.Count(c => c.IsVisible()) : 0;
}
