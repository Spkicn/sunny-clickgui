using System.Drawing;
using Sunny.ClickGui.Contracts;
using Sunny.ClickGui.Runtime;

namespace Sunny.ClickGui.UI;

internal sealed class IslandLayout
{
    public RectangleF Bounds;
    public RectangleF BrandRect;
    public RectangleF ClickGuiBtn;
    public RectangleF HudEditorTab;
    public RectangleF ConfigBtn;
    public RectangleF ResetBtn;
    public RectangleF SearchRect;
    public RectangleF SearchClearRect;
}

internal sealed class ParamLayout
{
    public ParamDescriptor Param = null!;
    public ModuleInstance? OwnerModule;
    public bool IsConfigParam;
    public RectangleF Bounds;
    public RectangleF InteractiveRect;
    public RectangleF ValueRect;
    public RectangleF EditBtnRect;
    public RectangleF GroupHeaderRect;
    public List<ParamLayout> Children = new();
}

internal sealed class ModuleLayout
{
    public CategoryState Category = null!;
    public ModuleInstance Module = null!;
    public RectangleF RowRect;
    public RectangleF WellClipRect;
    public RectangleF KeybindPillRect;
    public RectangleF ResetBtnRect;
    public List<ParamLayout> Params = new();
}

internal sealed class ProfileRowLayout
{
    public ProfileEntry Entry = null!;
    public RectangleF RowRect;
    public RectangleF SaveBtnRect;
    public RectangleF RenameBtnRect;
    public RectangleF DeleteBtnRect;
}

internal sealed class ProfilePanelLayout
{
    public RectangleF InputRect;
    public RectangleF ActionBtnRect; // Import or + Add
    public bool IsCreateAction;
    public RectangleF ListClipRect;
    public RectangleF ScrollThumbRect;
    public float ListContentHeight;
    public bool ListHasOverflow;
    public List<ProfileRowLayout> Rows = new();
}

internal sealed class PanelLayout
{
    public CategoryState Category = null!;
    public RectangleF Bounds;
    public RectangleF HeaderRect;
    public RectangleF BodyClipRect;
    public RectangleF ScrollThumbRect;
    public float ContentHeight;
    public bool HasOverflow;
    public List<ModuleLayout> Modules = new();
    public ProfilePanelLayout? Profile;
}

internal enum OverlayKind
{
    None,
    Dropdown,
    ColorPicker,
    GradientPicker,
    InputPicker
}

internal sealed class OverlayPopupState
{
    public OverlayKind Kind;
    public ParamDescriptor Param = null!;
    public ModuleInstance? OwnerModule;
    public bool IsConfigParam;
    public bool AlwaysSearch;
    public bool AlignLeft;
    public bool IsHudWidgetsPicker;
    public float CustomMinWidth;
    public string? SearchPlaceholder;
    public RectangleF AnchorRect;
    public RectangleF Bounds;
    public string FilterQuery = string.Empty;
    public double ScrollY;
    public double ScrollTargetY;
    public float ScrollMaxY;
    public RectangleF ScrollTrackRect;
    public RectangleF ScrollThumbRect;
    public int KeyboardFocusIdx = -1;
    public int ActiveGradientStop;
    public List<(string Value, string Sub, string Secondary)> PickerItems = new();
}

internal sealed class ConfigPopoverLayout
{
    public RectangleF Bounds;
    public RectangleF HeaderRect;
    public RectangleF KeybindPillRect;
    public RectangleF ResetBtnRect;
    public List<ParamLayout> Params = new();
}
