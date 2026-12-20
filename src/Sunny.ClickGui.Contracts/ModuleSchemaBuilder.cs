namespace Sunny.ClickGui.Contracts;

public sealed class GroupHandle
{
    public ParamDescriptor Descriptor { get; }

    internal GroupHandle(ParamDescriptor descriptor) => Descriptor = descriptor;

    public GroupHandle VisibleWhen(Func<bool> predicate)
    {
        Descriptor.VisibleWhen = predicate;
        return this;
    }
}

public sealed class ModuleSchemaBuilder
{
    private readonly List<ParamDescriptor> _target;
    private readonly Dictionary<string, ISettingRef> _settings;

    public ModuleSchemaBuilder(List<ParamDescriptor> target, Dictionary<string, ISettingRef> settings)
    {
        _target = target;
        _settings = settings;
    }

    public SettingRef<double> Float(
        string id,
        string label,
        double min,
        double max,
        double defaultValue,
        double step = 0.05,
        int decimals = 2)
    {
        var desc = new ParamDescriptor
        {
            Id = id,
            Label = label,
            Kind = ParamKind.Float,
            Min = min,
            Max = max,
            Step = step > 0 ? step : 0.05,
            Decimals = Math.Max(0, decimals)
        };
        var setting = new SettingRef<double>(
            desc,
            defaultValue,
            coerce: v =>
            {
                double snapped = Math.Round(v / desc.Step) * desc.Step;
                return Math.Clamp(snapped, min, max);
            });
        desc.Setting = setting;
        Register(desc, setting);
        return setting;
    }

    public SettingRef<bool> Bool(string id, string label, bool defaultValue = false)
    {
        var desc = new ParamDescriptor { Id = id, Label = label, Kind = ParamKind.Bool };
        var setting = new SettingRef<bool>(desc, defaultValue);
        desc.Setting = setting;
        Register(desc, setting);
        return setting;
    }

    public SettingRef<string> Enum(string id, string label, IReadOnlyList<string> options, int defaultIndex = 0)
    {
        var list = options.ToArray();
        int idx = list.Length == 0 ? 0 : Math.Clamp(defaultIndex, 0, list.Length - 1);
        string defVal = list.Length == 0 ? string.Empty : list[idx];
        var desc = new ParamDescriptor
        {
            Id = id,
            Label = label,
            Kind = ParamKind.Enum,
            Options = list
        };
        var setting = new SettingRef<string>(
            desc,
            defVal,
            coerce: v => list.Contains(v) ? v : defVal);
        desc.Setting = setting;
        Register(desc, setting);
        return setting;
    }

    public SettingRef<List<string>> Multi(
        string id,
        string label,
        IReadOnlyList<string> options,
        IEnumerable<string>? defaultSelected = null)
    {
        var list = options.ToArray();
        var defList = (defaultSelected ?? Array.Empty<string>())
            .Where(o => list.Contains(o))
            .Distinct()
            .ToList();

        var desc = new ParamDescriptor
        {
            Id = id,
            Label = label,
            Kind = ParamKind.Multi,
            Options = list
        };
        var setting = new SettingRef<List<string>>(
            desc,
            defList,
            cloneDefault: () => new List<string>(defList),
            coerce: v => (v ?? new List<string>()).Where(o => list.Contains(o)).Distinct().ToList());
        desc.Setting = setting;
        Register(desc, setting);
        return setting;
    }

    public SettingRef<RgbaColor> Color(string id, string label, string defaultHex = "#8FA8FF", double defaultAlpha = 0.85)
    {
        var def = RgbaColor.FromHex(defaultHex, defaultAlpha);
        var desc = new ParamDescriptor { Id = id, Label = label, Kind = ParamKind.Color };
        var setting = new SettingRef<RgbaColor>(
            desc,
            def,
            coerce: c => new RgbaColor(c.R, c.G, c.B, c.ClampedAlpha));
        desc.Setting = setting;
        Register(desc, setting);
        return setting;
    }

    public SettingRef<GradientValue> Gradient(
        string id,
        string label,
        IEnumerable<GradientStopValue> defaultStops,
        int defaultAngle = 90)
    {
        var def = new GradientValue(defaultAngle, defaultStops);
        var desc = new ParamDescriptor { Id = id, Label = label, Kind = ParamKind.Gradient };
        var setting = new SettingRef<GradientValue>(
            desc,
            def,
            cloneDefault: () => def.Clone(),
            coerce: g =>
            {
                if (g == null || g.Stops.Count < 2) return def.Clone();
                return new GradientValue(
                    g.Angle,
                    g.Stops.Take(5).Select(s => new GradientStopValue(Math.Clamp(s.Position, 0, 100), s.Color)));
            });
        desc.Setting = setting;
        Register(desc, setting);
        return setting;
    }

    public SettingRef<string> Text(string id, string label, string defaultValue = "", string placeholder = "")
        => Input(id, label, InputMode.Text, defaultValue, placeholder);

    public SettingRef<string> File(string id, string label, string defaultValue = "", string placeholder = "Select file…")
        => Input(id, label, InputMode.File, defaultValue, placeholder);

    public SettingRef<string> Folder(string id, string label, string defaultValue = "", string placeholder = "Select folder…")
        => Input(id, label, InputMode.Folder, defaultValue, placeholder);

    public SettingRef<string> Process(string id, string label, string defaultValue = "", string placeholder = "Select process…")
        => Input(id, label, InputMode.Process, defaultValue, placeholder);

    public SettingRef<string> Input(
        string id,
        string label,
        InputMode mode,
        string defaultValue = "",
        string placeholder = "")
    {
        var desc = new ParamDescriptor
        {
            Id = id,
            Label = label,
            Kind = ParamKind.Input,
            InputMode = mode,
            Placeholder = placeholder
        };
        var setting = new SettingRef<string>(desc, defaultValue ?? string.Empty, coerce: v => v ?? string.Empty);
        desc.Setting = setting;
        Register(desc, setting);
        return setting;
    }

    public GroupHandle Group(string id, string label, Action<ModuleSchemaBuilder> buildChildren, bool expanded = false)
    {
        var desc = new ParamDescriptor
        {
            Id = id,
            Label = label,
            Kind = ParamKind.Group,
            DefaultExpanded = expanded,
            Expanded = expanded
        };
        _target.Add(desc);
        var childBuilder = new ModuleSchemaBuilder(desc.Children, _settings);
        buildChildren(childBuilder);
        return new GroupHandle(desc);
    }

    private void Register(ParamDescriptor desc, ISettingRef setting)
    {
        _target.Add(desc);
        _settings[desc.Id] = setting;
    }
}
