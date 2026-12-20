namespace Sunny.ClickGui.Contracts;

public interface ISettingRef
{
    string Id { get; }
    ParamDescriptor Descriptor { get; }
    object? BoxedValue { get; }
    void SetBoxedValue(object? value, bool notify = true);
    void Reset(bool notify = true);
}

public sealed class SettingRef<T> : ISettingRef
{
    private readonly Func<T> _cloneDefault;
    private readonly Func<T, T> _coerce;
    private T _value;

    public SettingRef(
        ParamDescriptor descriptor,
        T defaultValue,
        Func<T>? cloneDefault = null,
        Func<T, T>? coerce = null)
    {
        Descriptor = descriptor;
        _cloneDefault = cloneDefault ?? (() => defaultValue);
        _coerce = coerce ?? (v => v);
        _value = _coerce(_cloneDefault());
    }

    public string Id => Descriptor.Id;
    public ParamDescriptor Descriptor { get; }

    public T Value
    {
        get => _value;
        set => SetValue(value, notify: true);
    }

    public object? BoxedValue => _value;

    public event Action<T>? Changed;

    public void SetValue(T next, bool notify = true)
    {
        T coerced = _coerce(next);
        if (EqualityComparer<T>.Default.Equals(_value, coerced) && typeof(T).IsValueType)
        {
            return;
        }
        _value = coerced;
        if (notify)
        {
            Changed?.Invoke(_value);
            Descriptor.OnChangeCallback?.Invoke(_value);
        }
    }

    public void SetBoxedValue(object? value, bool notify = true)
    {
        if (value is T typed)
        {
            SetValue(typed, notify);
        }
    }

    public void Reset(bool notify = true)
    {
        SetValue(_cloneDefault(), notify);
    }

    public SettingRef<T> VisibleWhen(Func<bool> predicate)
    {
        Descriptor.VisibleWhen = predicate;
        return this;
    }

    public SettingRef<T> OnChange(Action<T> handler)
    {
        Changed += handler;
        return this;
    }
}
