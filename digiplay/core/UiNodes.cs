using System;

namespace Digiplay;

// Tek birlesik UI kutusu: herhangi bir <div>, <img>, <span> tiklanabilir + :active/:disabled destekli olabilir.
// Event bagli degilse Interactive=false kalir -> PointerInput tarafinda sifir maliyet.
public class Box : LayoutBox
{
    bool _disabled;
    bool _pressed;

    public event Action<PointerEvent> Clicked;
    public event Action<PointerEvent> PointerDown;
    public event Action<PointerEvent> PointerUp;

    public bool Disabled
    {
        get => _disabled;
        set
        {
            if (_disabled == value)
                return;
            _disabled = value;
            if (_disabled && _pressed)
            {
                _pressed = false;
                RemoveState(BoxStyle.Pressed);
            }
            if (_disabled) AddState(BoxStyle.Disabled);
            else RemoveState(BoxStyle.Disabled);
        }
    }

    public bool IsPressed => _pressed;

    public override void OnPointerDown(PointerEvent e)
    {
        if (_disabled)
            return;
        _pressed = true;
        AddState(BoxStyle.Pressed);
        PointerDown?.Invoke(e);
    }

    public override void OnDrag(PointerEvent e)
    {
        if (_disabled)
            return;
        if (e.dragConsumed)
        {
            if (_pressed)
            {
                _pressed = false;
                RemoveState(BoxStyle.Pressed);
            }
            return;
        }
        // Standart iOS/Android/HTML buton hissi: parmak butonun disina cikinca pressed kalkar, geri girince doner.
        bool inside = Stage != null && Stage.Pointer.IsOver(this, e.screenPos.x, e.screenPos.y);
        if (inside && !_pressed)
        {
            _pressed = true;
            AddState(BoxStyle.Pressed);
        }
        else if (!inside && _pressed)
        {
            _pressed = false;
            RemoveState(BoxStyle.Pressed);
        }
    }

    public override void OnPointerUp(PointerEvent e)
    {
        if (_pressed)
        {
            _pressed = false;
            RemoveState(BoxStyle.Pressed);
        }
        if (!_disabled)
            PointerUp?.Invoke(e);
    }

    public override void OnPointerClick(PointerEvent e)
    {
        if (_disabled)
            return;
        if (Clicked != null)
        {
            Clicked.Invoke(e);
            e.Use();
        }
    }
}

public class VBox : Box
{
    public VBox() { Layout = LayoutMode.Vertical; }
}

public class HBox : Box
{
    public HBox() { Layout = LayoutMode.Horizontal; }
}

public class Label : Box
{
    public Label() { }
    public Label(string text, float size = 24f) { Text = text; TextSize = size; }
}

public class Image : Box
{
    public Image() { }
    public Image(Sprite sprite)
    {
        Sprite = sprite;
        if (sprite != null) { Width = sprite.LogicalWidth; Height = sprite.LogicalHeight; }
    }
}
