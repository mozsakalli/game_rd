using System;

namespace Digiplay;

// Dogrudan LayoutBox uzerinde kosan, sifir-alloc W3C CSS Flexbox (Yoga) cozucu.
// Cift agac yok, heap dizisi yok, LINQ/reflection yok — aotcompiler & vmint ile tam uyumlu.
// Standart Yoga Flexbox Level 1 + native row-gap/column-gap + space-evenly + CSS order.
internal static class FlexSolver
{
    static readonly FlexEdge[] Leading = { FlexEdge.Top, FlexEdge.Bottom, FlexEdge.Left, FlexEdge.Right };
    static readonly FlexEdge[] Trailing = { FlexEdge.Bottom, FlexEdge.Top, FlexEdge.Right, FlexEdge.Left };
    static readonly FlexEdge[] Pos = { FlexEdge.Top, FlexEdge.Bottom, FlexEdge.Left, FlexEdge.Right };
    static readonly FlexDim[] Dim = { FlexDim.Height, FlexDim.Height, FlexDim.Width, FlexDim.Width };

    static int _generationCount;

    // Ozyinelemeli cocuk tarama + order siralama icin tek paylasilan scratch tamponu (0 alloc).
    static LayoutBox[] _childBuf = new LayoutBox[64];
    static int _bufTop;

    public static void CalculateLayout(
        LayoutBox root,
        float parentWidth,
        float parentHeight,
        FlexTextDirection parentDirection = FlexTextDirection.LTR)
    {
        _generationCount++;
        ResolveDimensions(root);

        CalcStartWidth(root, parentWidth, out float width, out FlexMeasureMode widthMode);
        CalcStartHeight(root, parentWidth, parentHeight, out float height, out FlexMeasureMode heightMode);

        if (LayoutNodeInternal(
                root, width, height, parentDirection,
                widthMode, heightMode, parentWidth, parentHeight,
                performLayout: true))
        {
            SetPosition(root, root._fl.Direction, parentWidth, parentHeight, parentWidth);
        }
    }

    static bool IsUndef(float v) => float.IsNaN(v);

    static bool FloatsEqual(float a, float b)
        => IsUndef(a) ? IsUndef(b) : MathF.Abs(a - b) < 0.0001f;

    static float FMax(float a, float b)
    {
        if (float.IsNaN(a)) return b;
        if (float.IsNaN(b)) return a;
        return a > b ? a : b;
    }

    static float FMin(float a, float b)
    {
        if (float.IsNaN(a)) return b;
        if (float.IsNaN(b)) return a;
        return a < b ? a : b;
    }

    static float ResolveValue(FlexValue v, float parentSize) => v.Unit switch
    {
        FlexUnit.Point => v.Value,
        FlexUnit.Percent => v.Value * parentSize * 0.01f,
        _ => float.NaN,
    };

    // CSS box-sizing: content-box ise belirtilen boyut icerik alanidir -> Yoga'nin border-box uzayina +pad+border eklenir.
    static float ResolveDim(LayoutBox node, FlexValue v, FlexDirection axis, float axisParentSize, float parentWidth)
    {
        float r = ResolveValue(v, axisParentSize);
        if (!IsUndef(r) && node._flex.BoxSizing == FlexBoxSizing.ContentBox)
            r += PadBorderForAxis(node, axis, parentWidth);
        return r;
    }

    static float ResolveMargin(FlexValue v, float parentSize)
        => v.Unit == FlexUnit.Auto ? 0f : ResolveValue(v, parentSize);

    static bool IsRow(FlexDirection d) => d == FlexDirection.Row || d == FlexDirection.RowReverse;
    static bool IsColumn(FlexDirection d) => d == FlexDirection.Column || d == FlexDirection.ColumnReverse;

    static FlexDirection ResolveFlexDirection(FlexDirection dir, FlexTextDirection textDir)
    {
        if (textDir == FlexTextDirection.RTL)
        {
            if (dir == FlexDirection.Row) return FlexDirection.RowReverse;
            if (dir == FlexDirection.RowReverse) return FlexDirection.Row;
        }
        return dir;
    }

    static FlexDirection CrossDirection(FlexDirection dir, FlexTextDirection textDir)
        => IsColumn(dir) ? ResolveFlexDirection(FlexDirection.Row, textDir) : FlexDirection.Column;

    static FlexTextDirection ResolveTextDirection(LayoutBox node, FlexTextDirection parentDir)
    {
        if (node._flex.TextDirection == FlexTextDirection.Inherit)
            return parentDir > FlexTextDirection.Inherit ? parentDir : FlexTextDirection.LTR;
        return node._flex.TextDirection;
    }

    static float ResolveFlexGrow(LayoutBox node)
    {
        if (node.ParentBox() == null) return 0f;
        return IsUndef(node._flex.Grow) ? 0f : node._flex.Grow;
    }

    static float ResolveFlexShrink(LayoutBox node)
    {
        if (node.ParentBox() == null) return 0f;
        return IsUndef(node._flex.Shrink) ? 1f : node._flex.Shrink;
    }

    static FlexValue ResolveFlexBasis(LayoutBox node)
    {
        var b = node._flex.Basis;
        return (b.Unit != FlexUnit.Auto && b.Unit != FlexUnit.Undefined) ? b : FlexValue.Auto;
    }

    static bool IsFlex(LayoutBox node)
        => node._flex.PositionType == FlexPosition.Relative &&
           (ResolveFlexGrow(node) != 0f || ResolveFlexShrink(node) != 0f);

    static void ResolveDimensions(LayoutBox node)
    {
        if (node._flex.MaxWidth.Unit != FlexUnit.Undefined && node._flex.MaxWidth.Equals(node._flex.MinWidth))
            node._fl.ResolvedWidth = node._flex.MaxWidth;
        else
            node._fl.ResolvedWidth = node._flex.Width;

        if (node._flex.MaxHeight.Unit != FlexUnit.Undefined && node._flex.MaxHeight.Equals(node._flex.MinHeight))
            node._fl.ResolvedHeight = node._flex.MaxHeight;
        else
            node._fl.ResolvedHeight = node._flex.Height;
    }

    static FlexValue EdgeOrZero(in FlexEdges edges, FlexEdge e)
    {
        var v = edges.Get(e);
        return v.Unit != FlexUnit.Undefined ? v : FlexValue.Zero;
    }

    static float LeadingMargin(LayoutBox node, FlexDirection axis, float widthSize)
        => ResolveMargin(EdgeOrZero(in node._flex.Margin, Leading[(int)axis]), widthSize);

    static float TrailingMargin(LayoutBox node, FlexDirection axis, float widthSize)
        => ResolveMargin(EdgeOrZero(in node._flex.Margin, Trailing[(int)axis]), widthSize);

    static float LeadingPadding(LayoutBox node, FlexDirection axis, float widthSize)
        => FMax(ResolveValue(EdgeOrZero(in node._flex.Padding, Leading[(int)axis]), widthSize), 0f);

    static float TrailingPadding(LayoutBox node, FlexDirection axis, float widthSize)
        => FMax(ResolveValue(EdgeOrZero(in node._flex.Padding, Trailing[(int)axis]), widthSize), 0f);

    static float BorderEdge(LayoutBox node, FlexEdge e) => e switch
    {
        FlexEdge.Left => node.BorderLeft,
        FlexEdge.Top => node.BorderTop,
        FlexEdge.Right => node.BorderRight,
        _ => node.BorderBottom,
    };

    static float LeadingBorder(LayoutBox node, FlexDirection axis)
        => FMax(BorderEdge(node, Leading[(int)axis]), 0f);

    static float TrailingBorder(LayoutBox node, FlexDirection axis)
        => FMax(BorderEdge(node, Trailing[(int)axis]), 0f);

    static float LeadingPadBorder(LayoutBox node, FlexDirection axis, float widthSize)
        => LeadingPadding(node, axis, widthSize) + LeadingBorder(node, axis);

    static float TrailingPadBorder(LayoutBox node, FlexDirection axis, float widthSize)
        => TrailingPadding(node, axis, widthSize) + TrailingBorder(node, axis);

    static float MarginForAxis(LayoutBox node, FlexDirection axis, float widthSize)
        => LeadingMargin(node, axis, widthSize) + TrailingMargin(node, axis, widthSize);

    static float PadBorderForAxis(LayoutBox node, FlexDirection axis, float widthSize)
        => LeadingPadBorder(node, axis, widthSize) + TrailingPadBorder(node, axis, widthSize);

    static FlexAlign AlignItem(LayoutBox node, LayoutBox child)
    {
        var a = child._flex.AlignSelf == FlexAlign.Auto ? node._flex.AlignItems : child._flex.AlignSelf;
        if (a == FlexAlign.Baseline && IsColumn(node._flex.Direction))
            return FlexAlign.FlexStart;
        return a;
    }

    static float DimWithMargin(LayoutBox node, FlexDirection axis, float widthSize)
        => node._fl.GetMeasured(Dim[(int)axis]) + LeadingMargin(node, axis, widthSize) + TrailingMargin(node, axis, widthSize);

    static bool IsStyleDimDefined(LayoutBox node, FlexDirection axis, float parentSize)
    {
        var v = node._fl.GetResolved(Dim[(int)axis]);
        bool notDefined = v.Unit == FlexUnit.Auto || v.Unit == FlexUnit.Undefined ||
                          (v.Unit == FlexUnit.Point && v.Value < 0f) ||
                          (v.Unit == FlexUnit.Percent && (v.Value < 0f || IsUndef(parentSize)));
        return !notDefined;
    }

    static bool IsLayoutDimDefined(LayoutBox node, FlexDirection axis)
    {
        float v = node._fl.GetMeasured(Dim[(int)axis]);
        return !IsUndef(v) && v >= 0f;
    }

    static bool IsLeadingPosDefined(LayoutBox node, FlexDirection axis)
        => node._flex.Position.Get(Leading[(int)axis]).Unit != FlexUnit.Undefined;

    static bool IsTrailingPosDefined(LayoutBox node, FlexDirection axis)
        => node._flex.Position.Get(Trailing[(int)axis]).Unit != FlexUnit.Undefined;

    static float LeadingPosition(LayoutBox node, FlexDirection axis, float axisSize)
    {
        var v = node._flex.Position.Get(Leading[(int)axis]);
        return v.Unit == FlexUnit.Undefined ? 0f : ResolveValue(v, axisSize);
    }

    static float TrailingPosition(LayoutBox node, FlexDirection axis, float axisSize)
    {
        var v = node._flex.Position.Get(Trailing[(int)axis]);
        return v.Unit == FlexUnit.Undefined ? 0f : ResolveValue(v, axisSize);
    }

    static FlexValue MarginLeadingValue(LayoutBox node, FlexDirection axis)
        => node._flex.Margin.Get(Leading[(int)axis]);

    static FlexValue MarginTrailingValue(LayoutBox node, FlexDirection axis)
        => node._flex.Margin.Get(Trailing[(int)axis]);

    static float BoundAxisMinMax(LayoutBox node, FlexDirection axis, float value, float axisSize, float widthSize)
    {
        var d = Dim[(int)axis];
        float min = ResolveDim(node, node._flex.GetMinDim(d), axis, axisSize, widthSize);
        float max = ResolveDim(node, node._flex.GetMaxDim(d), axis, axisSize, widthSize);
        float res = value;
        if (!IsUndef(max) && max >= 0f && res > max) res = max;
        if (!IsUndef(min) && min >= 0f && res < min) res = min;
        return res;
    }

    static float BoundAxis(LayoutBox node, FlexDirection axis, float value, float axisSize, float widthSize)
        => FMax(BoundAxisMinMax(node, axis, value, axisSize, widthSize), PadBorderForAxis(node, axis, widthSize));

    static void SetChildTrailingPosition(LayoutBox node, LayoutBox child, FlexDirection axis)
    {
        var d = Dim[(int)axis];
        float size = child._fl.GetMeasured(d);
        child._fl.SetPos(Trailing[(int)axis], node._fl.GetMeasured(d) - size - child._fl.GetPos(Pos[(int)axis]));
    }

    static float RelativePosition(LayoutBox node, FlexDirection axis, float axisSize)
        => IsLeadingPosDefined(node, axis) ? LeadingPosition(node, axis, axisSize) : -TrailingPosition(node, axis, axisSize);

    static void ConstrainMaxSizeForMode(
        LayoutBox node, FlexDirection axis, float parentAxisSize, float parentWidth,
        ref FlexMeasureMode mode, ref float size)
    {
        float maxSize = ResolveDim(node, node._flex.GetMaxDim(Dim[(int)axis]), axis, parentAxisSize, parentWidth) +
                        MarginForAxis(node, axis, parentWidth);
        switch (mode)
        {
            case FlexMeasureMode.Exactly:
            case FlexMeasureMode.AtMost:
                if (!IsUndef(maxSize) && size >= maxSize)
                    size = maxSize;
                break;
            case FlexMeasureMode.Undefined:
                if (!IsUndef(maxSize))
                {
                    mode = FlexMeasureMode.AtMost;
                    size = maxSize;
                }
                break;
        }
    }

    static void SetPosition(LayoutBox node, FlexTextDirection direction, float mainSize, float crossSize, float parentWidth)
    {
        var dir = node.ParentBox() != null ? direction : FlexTextDirection.LTR;
        var mainAxis = ResolveFlexDirection(node._flex.Direction, dir);
        var crossAxis = CrossDirection(mainAxis, dir);

        float relMain = RelativePosition(node, mainAxis, mainSize);
        float relCross = RelativePosition(node, crossAxis, crossSize);

        node._fl.SetPos(Leading[(int)mainAxis], LeadingMargin(node, mainAxis, parentWidth) + relMain);
        node._fl.SetPos(Trailing[(int)mainAxis], TrailingMargin(node, mainAxis, parentWidth) + relMain);
        node._fl.SetPos(Leading[(int)crossAxis], LeadingMargin(node, crossAxis, parentWidth) + relCross);
        node._fl.SetPos(Trailing[(int)crossAxis], TrailingMargin(node, crossAxis, parentWidth) + relCross);
    }

    static bool IsScrollOverflow(LayoutBox node) => node.ScrollsX || node.ScrollsY;

    static void ComputeFlexBasisForChild(
        LayoutBox node, LayoutBox child,
        float width, FlexMeasureMode widthMode,
        float height, float parentWidth, float parentHeight,
        FlexMeasureMode heightMode, FlexTextDirection direction)
    {
        var mainAxis = ResolveFlexDirection(node._flex.Direction, direction);
        bool isMainAxisRow = IsRow(mainAxis);
        float mainAxisSize = isMainAxisRow ? width : height;
        float mainAxisParentSize = isMainAxisRow ? parentWidth : parentHeight;

        float resolvedFlexBasis = ResolveDim(child, ResolveFlexBasis(child), mainAxis, mainAxisParentSize, parentWidth);
        bool isRowStyleDimDefined = IsStyleDimDefined(child, FlexDirection.Row, parentWidth);
        bool isColStyleDimDefined = IsStyleDimDefined(child, FlexDirection.Column, parentHeight);

        if (!IsUndef(resolvedFlexBasis) && !IsUndef(mainAxisSize))
        {
            if (IsUndef(child._fl.ComputedFlexBasis))
                child._fl.ComputedFlexBasis = FMax(resolvedFlexBasis, PadBorderForAxis(child, mainAxis, parentWidth));
        }
        else if (isMainAxisRow && isRowStyleDimDefined)
        {
            child._fl.ComputedFlexBasis = FMax(
                ResolveDim(child, child._fl.ResolvedWidth, FlexDirection.Row, parentWidth, parentWidth),
                PadBorderForAxis(child, FlexDirection.Row, parentWidth));
        }
        else if (!isMainAxisRow && isColStyleDimDefined)
        {
            child._fl.ComputedFlexBasis = FMax(
                ResolveDim(child, child._fl.ResolvedHeight, FlexDirection.Column, parentHeight, parentWidth),
                PadBorderForAxis(child, FlexDirection.Column, parentWidth));
        }
        else
        {
            float childWidth = float.NaN;
            float childHeight = float.NaN;
            var childWidthMode = FlexMeasureMode.Undefined;
            var childHeightMode = FlexMeasureMode.Undefined;

            float marginRow = MarginForAxis(child, FlexDirection.Row, parentWidth);
            float marginCol = MarginForAxis(child, FlexDirection.Column, parentWidth);

            if (isRowStyleDimDefined)
            {
                childWidth = ResolveDim(child, child._fl.ResolvedWidth, FlexDirection.Row, parentWidth, parentWidth) + marginRow;
                childWidthMode = FlexMeasureMode.Exactly;
            }
            if (isColStyleDimDefined)
            {
                childHeight = ResolveDim(child, child._fl.ResolvedHeight, FlexDirection.Column, parentHeight, parentWidth) + marginCol;
                childHeightMode = FlexMeasureMode.Exactly;
            }

            if (!node.ScrollsX)
            {
                if (IsUndef(childWidth) && !IsUndef(width))
                {
                    childWidth = width;
                    childWidthMode = FlexMeasureMode.AtMost;
                }
            }
            if (!node.ScrollsY)
            {
                if (IsUndef(childHeight) && !IsUndef(height))
                {
                    childHeight = height;
                    childHeightMode = FlexMeasureMode.AtMost;
                }
            }

            if (!isMainAxisRow && !IsUndef(width) && !isRowStyleDimDefined &&
                widthMode == FlexMeasureMode.Exactly && AlignItem(node, child) == FlexAlign.Stretch)
            {
                childWidth = width;
                childWidthMode = FlexMeasureMode.Exactly;
            }
            if (isMainAxisRow && !IsUndef(height) && !isColStyleDimDefined &&
                heightMode == FlexMeasureMode.Exactly && AlignItem(node, child) == FlexAlign.Stretch)
            {
                childHeight = height;
                childHeightMode = FlexMeasureMode.Exactly;
            }

            if (!IsUndef(child._flex.AspectRatio))
            {
                if (!isMainAxisRow && childWidthMode == FlexMeasureMode.Exactly)
                {
                    child._fl.ComputedFlexBasis = FMax(
                        (childWidth - marginRow) / child._flex.AspectRatio,
                        PadBorderForAxis(child, FlexDirection.Column, parentWidth));
                    return;
                }
                if (isMainAxisRow && childHeightMode == FlexMeasureMode.Exactly)
                {
                    child._fl.ComputedFlexBasis = FMax(
                        (childHeight - marginCol) * child._flex.AspectRatio,
                        PadBorderForAxis(child, FlexDirection.Row, parentWidth));
                    return;
                }
            }

            ConstrainMaxSizeForMode(child, FlexDirection.Row, parentWidth, parentWidth, ref childWidthMode, ref childWidth);
            ConstrainMaxSizeForMode(child, FlexDirection.Column, parentHeight, parentWidth, ref childHeightMode, ref childHeight);

            LayoutNodeInternal(
                child, childWidth, childHeight, direction,
                childWidthMode, childHeightMode, parentWidth, parentHeight,
                performLayout: false);

            child._fl.ComputedFlexBasis = FMax(
                child._fl.GetMeasured(Dim[(int)mainAxis]),
                PadBorderForAxis(child, mainAxis, parentWidth));
        }

        child._fl.ComputedFlexBasisGeneration = _generationCount;
    }

    static void AbsoluteLayoutChild(
        LayoutBox node, LayoutBox child,
        float width, FlexMeasureMode widthMode,
        float height, FlexTextDirection direction)
    {
        var mainAxis = ResolveFlexDirection(node._flex.Direction, direction);
        var crossAxis = CrossDirection(mainAxis, direction);
        bool isMainAxisRow = IsRow(mainAxis);

        float childWidth = float.NaN;
        float childHeight = float.NaN;

        float marginRow = MarginForAxis(child, FlexDirection.Row, width);
        float marginCol = MarginForAxis(child, FlexDirection.Column, width);

        if (IsStyleDimDefined(child, FlexDirection.Row, width))
        {
            childWidth = ResolveDim(child, child._fl.ResolvedWidth, FlexDirection.Row, width, width) + marginRow;
        }
        else if (IsLeadingPosDefined(child, FlexDirection.Row) && IsTrailingPosDefined(child, FlexDirection.Row))
        {
            childWidth = node._fl.MeasuredWidth -
                         (LeadingBorder(node, FlexDirection.Row) + TrailingBorder(node, FlexDirection.Row)) -
                         (LeadingPosition(child, FlexDirection.Row, width) + TrailingPosition(child, FlexDirection.Row, width));
            childWidth = BoundAxis(child, FlexDirection.Row, childWidth, width, width);
        }

        if (IsStyleDimDefined(child, FlexDirection.Column, height))
        {
            childHeight = ResolveDim(child, child._fl.ResolvedHeight, FlexDirection.Column, height, width) + marginCol;
        }
        else if (IsLeadingPosDefined(child, FlexDirection.Column) && IsTrailingPosDefined(child, FlexDirection.Column))
        {
            childHeight = node._fl.MeasuredHeight -
                          (LeadingBorder(node, FlexDirection.Column) + TrailingBorder(node, FlexDirection.Column)) -
                          (LeadingPosition(child, FlexDirection.Column, height) + TrailingPosition(child, FlexDirection.Column, height));
            childHeight = BoundAxis(child, FlexDirection.Column, childHeight, height, width);
        }

        if (IsUndef(childWidth) != IsUndef(childHeight) && !IsUndef(child._flex.AspectRatio))
        {
            if (IsUndef(childWidth))
            {
                childWidth = marginRow + FMax(
                    (childHeight - marginCol) * child._flex.AspectRatio,
                    PadBorderForAxis(child, FlexDirection.Column, width));
            }
            else if (IsUndef(childHeight))
            {
                childHeight = marginCol + FMax(
                    (childWidth - marginRow) / child._flex.AspectRatio,
                    PadBorderForAxis(child, FlexDirection.Row, width));
            }
        }

        if (IsUndef(childWidth) || IsUndef(childHeight))
        {
            var cwMode = IsUndef(childWidth) ? FlexMeasureMode.Undefined : FlexMeasureMode.Exactly;
            var chMode = IsUndef(childHeight) ? FlexMeasureMode.Undefined : FlexMeasureMode.Exactly;

            if (!isMainAxisRow && IsUndef(childWidth) && widthMode != FlexMeasureMode.Undefined && width > 0f)
            {
                childWidth = width;
                cwMode = FlexMeasureMode.AtMost;
            }

            LayoutNodeInternal(
                child, childWidth, childHeight, direction,
                cwMode, chMode, childWidth, childHeight,
                performLayout: false);

            childWidth = child._fl.MeasuredWidth + MarginForAxis(child, FlexDirection.Row, width);
            childHeight = child._fl.MeasuredHeight + MarginForAxis(child, FlexDirection.Column, width);
        }

        LayoutNodeInternal(
            child, childWidth, childHeight, direction,
            FlexMeasureMode.Exactly, FlexMeasureMode.Exactly,
            childWidth, childHeight, performLayout: true);

        if (IsLeadingPosDefined(child, mainAxis))
        {
            float axisSize = isMainAxisRow ? width : height;
            child._fl.SetPos(Leading[(int)mainAxis],
                LeadingPosition(child, mainAxis, axisSize) +
                LeadingBorder(node, mainAxis) +
                LeadingMargin(child, mainAxis, width));
        }
        else if (IsTrailingPosDefined(child, mainAxis))
        {
            float axisSize = isMainAxisRow ? width : height;
            child._fl.SetPos(Leading[(int)mainAxis],
                node._fl.GetMeasured(Dim[(int)mainAxis]) -
                child._fl.GetMeasured(Dim[(int)mainAxis]) -
                TrailingBorder(node, mainAxis) -
                TrailingMargin(child, mainAxis, width) -
                TrailingPosition(child, mainAxis, axisSize));
        }
        else if (node._flex.JustifyContent == FlexJustify.Center)
        {
            child._fl.SetPos(Leading[(int)mainAxis],
                (node._fl.GetMeasured(Dim[(int)mainAxis]) - child._fl.GetMeasured(Dim[(int)mainAxis])) * 0.5f);
        }
        else if (node._flex.JustifyContent == FlexJustify.FlexEnd)
        {
            child._fl.SetPos(Leading[(int)mainAxis],
                node._fl.GetMeasured(Dim[(int)mainAxis]) - child._fl.GetMeasured(Dim[(int)mainAxis]));
        }

        if (IsLeadingPosDefined(child, crossAxis))
        {
            float axisSize = isMainAxisRow ? height : width;
            child._fl.SetPos(Leading[(int)crossAxis],
                LeadingPosition(child, crossAxis, axisSize) +
                LeadingBorder(node, crossAxis) +
                LeadingMargin(child, crossAxis, width));
        }
        else if (IsTrailingPosDefined(child, crossAxis))
        {
            float axisSize = isMainAxisRow ? height : width;
            child._fl.SetPos(Leading[(int)crossAxis],
                node._fl.GetMeasured(Dim[(int)crossAxis]) -
                child._fl.GetMeasured(Dim[(int)crossAxis]) -
                TrailingBorder(node, crossAxis) -
                TrailingMargin(child, crossAxis, width) -
                TrailingPosition(child, crossAxis, axisSize));
        }
        else if (AlignItem(node, child) == FlexAlign.Center)
        {
            child._fl.SetPos(Leading[(int)crossAxis],
                (node._fl.GetMeasured(Dim[(int)crossAxis]) - child._fl.GetMeasured(Dim[(int)crossAxis])) * 0.5f);
        }
        else if ((AlignItem(node, child) == FlexAlign.FlexEnd) != (node._flex.Wrap == FlexWrap.WrapReverse))
        {
            child._fl.SetPos(Leading[(int)crossAxis],
                node._fl.GetMeasured(Dim[(int)crossAxis]) - child._fl.GetMeasured(Dim[(int)crossAxis]));
        }
    }

    static void MeasureIntrinsicDimensions(
        LayoutBox node,
        float availableWidth, float availableHeight,
        FlexMeasureMode widthMode, FlexMeasureMode heightMode,
        float parentWidth, float parentHeight)
    {
        float padRow = PadBorderForAxis(node, FlexDirection.Row, availableWidth);
        float padCol = PadBorderForAxis(node, FlexDirection.Column, availableWidth);
        float marRow = MarginForAxis(node, FlexDirection.Row, availableWidth);
        float marCol = MarginForAxis(node, FlexDirection.Column, availableWidth);

        float innerW = IsUndef(availableWidth) ? availableWidth : FMax(0f, availableWidth - marRow - padRow);
        float innerH = IsUndef(availableHeight) ? availableHeight : FMax(0f, availableHeight - marCol - padCol);

        if (widthMode == FlexMeasureMode.Exactly && heightMode == FlexMeasureMode.Exactly)
        {
            node._fl.MeasuredWidth = BoundAxis(node, FlexDirection.Row, availableWidth - marRow, parentWidth, parentWidth);
            node._fl.MeasuredHeight = BoundAxis(node, FlexDirection.Column, availableHeight - marCol, parentHeight, parentWidth);
            return;
        }

        node.MeasureIntrinsic(innerW, widthMode, innerH, heightMode, out float mw, out float mh);

        float w = (widthMode == FlexMeasureMode.Undefined || widthMode == FlexMeasureMode.AtMost)
            ? mw + padRow
            : availableWidth - marRow;
        node._fl.MeasuredWidth = BoundAxis(node, FlexDirection.Row, w, availableWidth, availableWidth);

        float h = (heightMode == FlexMeasureMode.Undefined || heightMode == FlexMeasureMode.AtMost)
            ? mh + padCol
            : availableHeight - marCol;
        node._fl.MeasuredHeight = BoundAxis(node, FlexDirection.Column, h, availableHeight, availableWidth);
    }

    static void EmptyContainerSetMeasuredDimensions(
        LayoutBox node,
        float availableWidth, float availableHeight,
        FlexMeasureMode widthMode, FlexMeasureMode heightMode,
        float parentWidth, float parentHeight)
    {
        float padRow = PadBorderForAxis(node, FlexDirection.Row, parentWidth);
        float padCol = PadBorderForAxis(node, FlexDirection.Column, parentWidth);
        float marRow = MarginForAxis(node, FlexDirection.Row, parentWidth);
        float marCol = MarginForAxis(node, FlexDirection.Column, parentWidth);

        float w = (widthMode == FlexMeasureMode.Undefined || widthMode == FlexMeasureMode.AtMost)
            ? padRow : availableWidth - marRow;
        node._fl.MeasuredWidth = BoundAxis(node, FlexDirection.Row, w, parentWidth, parentWidth);

        float h = (heightMode == FlexMeasureMode.Undefined || heightMode == FlexMeasureMode.AtMost)
            ? padCol : availableHeight - marCol;
        node._fl.MeasuredHeight = BoundAxis(node, FlexDirection.Column, h, parentHeight, parentWidth);
    }

    static bool FixedSizeSetMeasuredDimensions(
        LayoutBox node,
        float availableWidth, float availableHeight,
        FlexMeasureMode widthMode, FlexMeasureMode heightMode,
        float parentWidth, float parentHeight)
    {
        if ((widthMode == FlexMeasureMode.AtMost && availableWidth <= 0f) ||
            (heightMode == FlexMeasureMode.AtMost && availableHeight <= 0f) ||
            (widthMode == FlexMeasureMode.Exactly && heightMode == FlexMeasureMode.Exactly))
        {
            float marCol = MarginForAxis(node, FlexDirection.Column, parentWidth);
            float marRow = MarginForAxis(node, FlexDirection.Row, parentWidth);

            float w = (IsUndef(availableWidth) || (widthMode == FlexMeasureMode.AtMost && availableWidth < 0f))
                ? 0f : availableWidth - marRow;
            node._fl.MeasuredWidth = BoundAxis(node, FlexDirection.Row, w, parentWidth, parentWidth);

            float h = (IsUndef(availableHeight) || (heightMode == FlexMeasureMode.AtMost && availableHeight < 0f))
                ? 0f : availableHeight - marCol;
            node._fl.MeasuredHeight = BoundAxis(node, FlexDirection.Column, h, parentHeight, parentWidth);
            return true;
        }
        return false;
    }

    // Aktif flex cocuklarini paylasilan scratch tamponuna toplar; order != 0 varsa kararli siralar.
    static int CollectChildren(LayoutBox node, out int bufStart, out int relCount)
    {
        bufStart = _bufTop;
        relCount = 0;
        bool hasOrder = false;

        for (var t = node.FirstChild; t != null; t = t.NextSibling)
        {
            if (t is not LayoutBox b || !b.Visible || b._destroyed || b.IgnoreLayout)
                continue;
            if (_bufTop == _childBuf.Length)
                Array.Resize(ref _childBuf, _childBuf.Length * 2);
            _childBuf[_bufTop++] = b;
            if (b._flex.PositionType != FlexPosition.Absolute)
                relCount++;
            if (b._flex.Order != 0)
                hasOrder = true;
        }

        int count = _bufTop - bufStart;
        if (hasOrder && count > 1)
        {
            for (int i = 1; i < count; i++)
            {
                var key = _childBuf[bufStart + i];
                int ko = key._flex.Order;
                int j = i - 1;
                while (j >= 0 && _childBuf[bufStart + j]._flex.Order > ko)
                {
                    _childBuf[bufStart + j + 1] = _childBuf[bufStart + j];
                    j--;
                }
                _childBuf[bufStart + j + 1] = key;
            }
        }
        return count;
    }

    static void LayoutImpl(
        LayoutBox node,
        float availableWidth, float availableHeight,
        FlexTextDirection parentDirection,
        FlexMeasureMode widthMode, FlexMeasureMode heightMode,
        float parentWidth, float parentHeight,
        bool performLayout)
    {
        var direction = ResolveTextDirection(node, parentDirection);
        node._fl.Direction = direction;

        int childCount = CollectChildren(node, out int bufStart, out int relCount);
        try
        {
            // Yaprak (veya yalniz absolute cocuklu) metin/sprite kutusu: icerik olcumu yap.
            if (relCount == 0 && node.HasIntrinsicMeasure)
            {
                MeasureIntrinsicDimensions(node, availableWidth, availableHeight, widthMode, heightMode, parentWidth, parentHeight);
                if (performLayout && childCount > 0)
                {
                    float padRow = PadBorderForAxis(node, FlexDirection.Row, parentWidth);
                    float padCol = PadBorderForAxis(node, FlexDirection.Column, parentWidth);
                    float innerW = FMax(0f, node._fl.MeasuredWidth - padRow);
                    float innerH = FMax(0f, node._fl.MeasuredHeight - padCol);
                    for (int i = 0; i < childCount; i++)
                    {
                        var abs = _childBuf[bufStart + i];
                        ResolveDimensions(abs);
                        var cd = ResolveTextDirection(abs, direction);
                        SetPosition(abs, cd, innerW, innerH, innerW);
                        AbsoluteLayoutChild(node, abs, innerW, FlexMeasureMode.Exactly, innerH, direction);
                    }
                }
                return;
            }

            if (childCount == 0)
            {
                EmptyContainerSetMeasuredDimensions(node, availableWidth, availableHeight, widthMode, heightMode, parentWidth, parentHeight);
                return;
            }

            if (!performLayout && FixedSizeSetMeasuredDimensions(node, availableWidth, availableHeight, widthMode, heightMode, parentWidth, parentHeight))
                return;

            node._fl.HadOverflow = false;

            // ADIM 1: EKSEN VE DOLGU DEGERLERI
            var mainAxis = ResolveFlexDirection(node._flex.Direction, direction);
            var crossAxis = CrossDirection(mainAxis, direction);
            bool isMainAxisRow = IsRow(mainAxis);
            var justifyContent = node._flex.JustifyContent;
            bool isWrap = node._flex.Wrap != FlexWrap.NoWrap;

            float mainGap = isMainAxisRow ? FMax(0f, node._flex.ColumnGap) : FMax(0f, node._flex.RowGap);
            float crossGap = isMainAxisRow ? FMax(0f, node._flex.RowGap) : FMax(0f, node._flex.ColumnGap);

            float mainAxisParentSize = isMainAxisRow ? parentWidth : parentHeight;
            float crossAxisParentSize = isMainAxisRow ? parentHeight : parentWidth;

            LayoutBox firstAbsolute = null;
            LayoutBox curAbsolute = null;

            float leadPadBorderMain = LeadingPadBorder(node, mainAxis, parentWidth);
            float trailPadBorderMain = TrailingPadBorder(node, mainAxis, parentWidth);
            float leadPadBorderCross = LeadingPadBorder(node, crossAxis, parentWidth);
            float padBorderMain = PadBorderForAxis(node, mainAxis, parentWidth);
            float padBorderCross = PadBorderForAxis(node, crossAxis, parentWidth);

            var measureModeMain = isMainAxisRow ? widthMode : heightMode;
            var measureModeCross = isMainAxisRow ? heightMode : widthMode;

            float padBorderRow = isMainAxisRow ? padBorderMain : padBorderCross;
            float padBorderCol = isMainAxisRow ? padBorderCross : padBorderMain;

            float marginRow = MarginForAxis(node, FlexDirection.Row, parentWidth);
            float marginCol = MarginForAxis(node, FlexDirection.Column, parentWidth);

            // ADIM 2: KULLANILABILIR IC ALAN
            float minInnerW = ResolveDim(node, node._flex.MinWidth, FlexDirection.Row, parentWidth, parentWidth) - marginRow - padBorderRow;
            float maxInnerW = ResolveDim(node, node._flex.MaxWidth, FlexDirection.Row, parentWidth, parentWidth) - marginRow - padBorderRow;
            float minInnerH = ResolveDim(node, node._flex.MinHeight, FlexDirection.Column, parentHeight, parentWidth) - marginCol - padBorderCol;
            float maxInnerH = ResolveDim(node, node._flex.MaxHeight, FlexDirection.Column, parentHeight, parentWidth) - marginCol - padBorderCol;

            float minInnerMain = isMainAxisRow ? minInnerW : minInnerH;
            float maxInnerMain = isMainAxisRow ? maxInnerW : maxInnerH;

            float availInnerW = availableWidth - marginRow - padBorderRow;
            if (!IsUndef(availInnerW))
                availInnerW = FMax(FMin(availInnerW, maxInnerW), minInnerW);

            float availInnerH = availableHeight - marginCol - padBorderCol;
            if (!IsUndef(availInnerH))
                availInnerH = FMax(FMin(availInnerH, maxInnerH), minInnerH);

            float availInnerMain = isMainAxisRow ? availInnerW : availInnerH;
            float availInnerCross = isMainAxisRow ? availInnerH : availInnerW;

            LayoutBox singleFlexChild = null;
            if (measureModeMain == FlexMeasureMode.Exactly)
            {
                for (int i = 0; i < childCount; i++)
                {
                    var child = _childBuf[bufStart + i];
                    if (singleFlexChild != null)
                    {
                        if (IsFlex(child)) { singleFlexChild = null; break; }
                    }
                    else if (ResolveFlexGrow(child) > 0f && ResolveFlexShrink(child) > 0f)
                    {
                        singleFlexChild = child;
                    }
                }
            }

            float totalOuterFlexBasis = 0f;

            // ADIM 3: HER COCUK ICIN FLEX BASIS
            for (int i = 0; i < childCount; i++)
            {
                var child = _childBuf[bufStart + i];
                ResolveDimensions(child);

                if (performLayout)
                {
                    var cd = ResolveTextDirection(child, direction);
                    SetPosition(child, cd, availInnerMain, availInnerCross, availInnerW);
                }

                if (child._flex.PositionType == FlexPosition.Absolute)
                {
                    if (firstAbsolute == null) firstAbsolute = child;
                    if (curAbsolute != null) curAbsolute._fl.NextChild = child;
                    curAbsolute = child;
                    child._fl.NextChild = null;
                }
                else
                {
                    if (child == singleFlexChild)
                    {
                        child._fl.ComputedFlexBasisGeneration = _generationCount;
                        child._fl.ComputedFlexBasis = 0f;
                    }
                    else
                    {
                        ComputeFlexBasisForChild(
                            node, child,
                            availInnerW, widthMode,
                            availInnerH, availInnerW, availInnerH,
                            heightMode, direction);
                    }
                    totalOuterFlexBasis += child._fl.ComputedFlexBasis + MarginForAxis(child, mainAxis, availInnerW);
                }
            }

            if (relCount > 1)
                totalOuterFlexBasis += mainGap * (relCount - 1);

            bool flexBasisOverflows = measureModeMain != FlexMeasureMode.Undefined && totalOuterFlexBasis > availInnerMain;
            if (isWrap && flexBasisOverflows && measureModeMain == FlexMeasureMode.AtMost)
                measureModeMain = FlexMeasureMode.Exactly;

            // ADIM 4: SATIRLARA AYIRMA (FLEX LINES)
            int startOfLine = 0;
            int endOfLine = 0;
            int lineCount = 0;
            float totalLineCross = 0f;
            float maxLineMain = 0f;

            while (endOfLine < childCount)
            {
                int itemsOnLine = 0;
                float sizeConsumed = 0f;
                float sizeConsumedMin = 0f;
                float totalGrow = 0f;
                float totalShrinkScaled = 0f;

                LayoutBox firstRel = null;
                LayoutBox curRel = null;

                for (int i = startOfLine; i < childCount; i++)
                {
                    var child = _childBuf[bufStart + i];
                    child._fl.LineIndex = lineCount;

                    if (child._flex.PositionType != FlexPosition.Absolute)
                    {
                        float childMarginMain = MarginForAxis(child, mainAxis, availInnerW);
                        float basisMax = FMin(ResolveDim(child, child._flex.GetMaxDim(Dim[(int)mainAxis]), mainAxis, mainAxisParentSize, availInnerW), child._fl.ComputedFlexBasis);
                        float basisMinMax = FMax(ResolveDim(child, child._flex.GetMinDim(Dim[(int)mainAxis]), mainAxis, mainAxisParentSize, availInnerW), basisMax);
                        float gapBefore = itemsOnLine > 0 ? mainGap : 0f;

                        if (sizeConsumedMin + gapBefore + basisMinMax + childMarginMain > availInnerMain + 0.01f &&
                            isWrap && itemsOnLine > 0)
                        {
                            break;
                        }

                        sizeConsumedMin += gapBefore + basisMinMax + childMarginMain;
                        sizeConsumed += gapBefore + basisMinMax + childMarginMain;
                        itemsOnLine++;

                        if (IsFlex(child))
                        {
                            totalGrow += ResolveFlexGrow(child);
                            totalShrinkScaled += -ResolveFlexShrink(child) * child._fl.ComputedFlexBasis;
                        }

                        if (firstRel == null) firstRel = child;
                        if (curRel != null) curRel._fl.NextChild = child;
                        curRel = child;
                        child._fl.NextChild = null;
                    }
                    endOfLine++;
                }

                if (totalGrow > 0f && totalGrow < 1f) totalGrow = 1f;
                if (totalShrinkScaled > 0f && totalShrinkScaled < 1f) totalShrinkScaled = 1f;

                bool canSkipFlex = !performLayout && measureModeCross == FlexMeasureMode.Exactly;
                float leadingMainDim = 0f;
                float betweenMainDim = mainGap;

                // ADIM 5: ANA EKSENDE ESNEK UZUNLUKLARI COZ
                if (measureModeMain != FlexMeasureMode.Exactly)
                {
                    if (!IsUndef(minInnerMain) && sizeConsumed < minInnerMain)
                        availInnerMain = minInnerMain;
                    else if (!IsUndef(maxInnerMain) && sizeConsumed > maxInnerMain)
                        availInnerMain = maxInnerMain;
                    else if (totalGrow == 0f || ResolveFlexGrow(node) == 0f)
                        availInnerMain = sizeConsumed;
                }

                float remainingFree = 0f;
                if (!IsUndef(availInnerMain))
                    remainingFree = availInnerMain - sizeConsumed;
                else if (sizeConsumed < 0f)
                    remainingFree = -sizeConsumed;

                float origRemainingFree = remainingFree;
                float deltaFree = 0f;

                if (!canSkipFlex)
                {
                    // 1. tur: min/max sinirina takilanlari dondur
                    float deltaShrink = 0f;
                    float deltaGrow = 0f;
                    curRel = firstRel;
                    while (curRel != null)
                    {
                        float basis = FMin(
                            ResolveDim(curRel, curRel._flex.GetMaxDim(Dim[(int)mainAxis]), mainAxis, mainAxisParentSize, availInnerW),
                            FMax(ResolveDim(curRel, curRel._flex.GetMinDim(Dim[(int)mainAxis]), mainAxis, mainAxisParentSize, availInnerW), curRel._fl.ComputedFlexBasis));

                        if (remainingFree < 0f)
                        {
                            float sf = -ResolveFlexShrink(curRel) * basis;
                            if (sf != 0f)
                            {
                                float baseSize = basis + remainingFree / totalShrinkScaled * sf;
                                float boundSize = BoundAxis(curRel, mainAxis, baseSize, availInnerMain, availInnerW);
                                if (baseSize != boundSize)
                                {
                                    deltaFree -= boundSize - basis;
                                    deltaShrink -= sf;
                                }
                            }
                        }
                        else if (remainingFree > 0f)
                        {
                            float gf = ResolveFlexGrow(curRel);
                            if (gf != 0f)
                            {
                                float baseSize = basis + remainingFree / totalGrow * gf;
                                float boundSize = BoundAxis(curRel, mainAxis, baseSize, availInnerMain, availInnerW);
                                if (baseSize != boundSize)
                                {
                                    deltaFree -= boundSize - basis;
                                    deltaGrow -= gf;
                                }
                            }
                        }
                        curRel = curRel._fl.NextChild;
                    }

                    totalShrinkScaled += deltaShrink;
                    totalGrow += deltaGrow;
                    remainingFree += deltaFree;

                    // 2. tur: nihai ana eksen boyutlarini yaz ve cocugu ozyinelemeli coz
                    deltaFree = 0f;
                    curRel = firstRel;
                    while (curRel != null)
                    {
                        float basis = FMin(
                            ResolveDim(curRel, curRel._flex.GetMaxDim(Dim[(int)mainAxis]), mainAxis, mainAxisParentSize, availInnerW),
                            FMax(ResolveDim(curRel, curRel._flex.GetMinDim(Dim[(int)mainAxis]), mainAxis, mainAxisParentSize, availInnerW), curRel._fl.ComputedFlexBasis));
                        float updatedMain = basis;

                        if (remainingFree < 0f)
                        {
                            float sf = -ResolveFlexShrink(curRel) * basis;
                            if (sf != 0f)
                            {
                                float cs = totalShrinkScaled == 0f
                                    ? basis + sf
                                    : basis + (remainingFree / totalShrinkScaled) * sf;
                                updatedMain = BoundAxis(curRel, mainAxis, cs, availInnerMain, availInnerW);
                            }
                        }
                        else if (remainingFree > 0f)
                        {
                            float gf = ResolveFlexGrow(curRel);
                            if (gf != 0f)
                            {
                                updatedMain = BoundAxis(
                                    curRel, mainAxis,
                                    basis + remainingFree / totalGrow * gf,
                                    availInnerMain, availInnerW);
                            }
                        }

                        deltaFree -= updatedMain - basis;

                        float mMain = MarginForAxis(curRel, mainAxis, availInnerW);
                        float mCross = MarginForAxis(curRel, crossAxis, availInnerW);

                        float childMainSize = updatedMain + mMain;
                        var childMainMode = FlexMeasureMode.Exactly;
                        float childCrossSize;
                        FlexMeasureMode childCrossMode;

                        if (!IsUndef(availInnerCross) &&
                            !IsStyleDimDefined(curRel, crossAxis, availInnerCross) &&
                            measureModeCross == FlexMeasureMode.Exactly &&
                            !(isWrap && flexBasisOverflows) &&
                            AlignItem(node, curRel) == FlexAlign.Stretch)
                        {
                            childCrossSize = availInnerCross;
                            childCrossMode = FlexMeasureMode.Exactly;
                        }
                        else if (!IsStyleDimDefined(curRel, crossAxis, availInnerCross))
                        {
                            childCrossSize = availInnerCross;
                            childCrossMode = IsUndef(childCrossSize) ? FlexMeasureMode.Undefined : FlexMeasureMode.AtMost;
                        }
                        else
                        {
                            childCrossSize = ResolveDim(curRel, curRel._fl.GetResolved(Dim[(int)crossAxis]), crossAxis, availInnerCross, availInnerW) + mCross;
                            bool loosePct = curRel._fl.GetResolved(Dim[(int)crossAxis]).Unit == FlexUnit.Percent &&
                                            measureModeCross != FlexMeasureMode.Exactly;
                            childCrossMode = (IsUndef(childCrossSize) || loosePct)
                                ? FlexMeasureMode.Undefined : FlexMeasureMode.Exactly;
                        }

                        if (!IsUndef(curRel._flex.AspectRatio))
                        {
                            float v = isMainAxisRow
                                ? (childMainSize - mMain) / curRel._flex.AspectRatio
                                : (childMainSize - mMain) * curRel._flex.AspectRatio;
                            childCrossSize = FMax(v, PadBorderForAxis(curRel, crossAxis, availInnerW));
                            childCrossMode = FlexMeasureMode.Exactly;

                            if (IsFlex(curRel))
                            {
                                childCrossSize = FMin(childCrossSize - mCross, availInnerCross);
                                childMainSize = mMain + (isMainAxisRow
                                    ? childCrossSize * curRel._flex.AspectRatio
                                    : childCrossSize / curRel._flex.AspectRatio);
                            }
                            childCrossSize += mCross;
                        }

                        ConstrainMaxSizeForMode(curRel, mainAxis, availInnerMain, availInnerW, ref childMainMode, ref childMainSize);
                        ConstrainMaxSizeForMode(curRel, crossAxis, availInnerCross, availInnerW, ref childCrossMode, ref childCrossSize);

                        bool requiresStretch = !IsStyleDimDefined(curRel, crossAxis, availInnerCross) &&
                                               AlignItem(node, curRel) == FlexAlign.Stretch;

                        float cw = isMainAxisRow ? childMainSize : childCrossSize;
                        float ch = isMainAxisRow ? childCrossSize : childMainSize;
                        var cwMode = isMainAxisRow ? childMainMode : childCrossMode;
                        var chMode = isMainAxisRow ? childCrossMode : childMainMode;

                        LayoutNodeInternal(
                            curRel, cw, ch, direction,
                            cwMode, chMode, availInnerW, availInnerH,
                            performLayout && !requiresStretch);

                        if (curRel._fl.HadOverflow)
                            node._fl.HadOverflow = true;

                        curRel = curRel._fl.NextChild;
                    }
                }

                remainingFree = origRemainingFree + deltaFree;
                if (remainingFree < 0f)
                    node._fl.HadOverflow = true;

                // ADIM 6: ANA EKSEN HIZALAMA (JUSTIFY-CONTENT + MARGIN:AUTO + NATIVE GAP)
                if (measureModeMain == FlexMeasureMode.AtMost && remainingFree > 0f)
                {
                    var minMain = node._flex.GetMinDim(Dim[(int)mainAxis]);
                    float minMainVal = ResolveDim(node, minMain, mainAxis, mainAxisParentSize, parentWidth);
                    if (minMain.Unit != FlexUnit.Undefined && minMainVal >= 0f)
                        remainingFree = FMax(0f, minMainVal - (availInnerMain - remainingFree));
                    else
                        remainingFree = 0f;
                }

                int autoMargins = 0;
                for (int i = startOfLine; i < endOfLine; i++)
                {
                    var child = _childBuf[bufStart + i];
                    if (child._flex.PositionType == FlexPosition.Relative)
                    {
                        if (MarginLeadingValue(child, mainAxis).Unit == FlexUnit.Auto) autoMargins++;
                        if (MarginTrailingValue(child, mainAxis).Unit == FlexUnit.Auto) autoMargins++;
                    }
                }

                if (autoMargins == 0)
                {
                    switch (justifyContent)
                    {
                        case FlexJustify.Center:
                            leadingMainDim = remainingFree * 0.5f;
                            break;
                        case FlexJustify.FlexEnd:
                            leadingMainDim = remainingFree;
                            break;
                        case FlexJustify.SpaceBetween:
                            if (itemsOnLine > 1)
                                betweenMainDim = mainGap + FMax(remainingFree, 0f) / (itemsOnLine - 1);
                            break;
                        case FlexJustify.SpaceAround:
                            if (itemsOnLine > 0)
                            {
                                if (remainingFree >= 0f)
                                {
                                    float extra = remainingFree / itemsOnLine;
                                    leadingMainDim = extra * 0.5f;
                                    betweenMainDim = mainGap + extra;
                                }
                                else
                                {
                                    leadingMainDim = remainingFree * 0.5f;
                                }
                            }
                            break;
                        case FlexJustify.SpaceEvenly:
                            if (itemsOnLine > 0)
                            {
                                if (remainingFree >= 0f)
                                {
                                    float extra = remainingFree / (itemsOnLine + 1);
                                    leadingMainDim = extra;
                                    betweenMainDim = mainGap + extra;
                                }
                                else
                                {
                                    leadingMainDim = remainingFree * 0.5f;
                                }
                            }
                            break;
                    }
                }

                float mainDim = leadPadBorderMain + leadingMainDim;
                float crossDim = 0f;
                int relPlaced = 0;

                for (int i = startOfLine; i < endOfLine; i++)
                {
                    var child = _childBuf[bufStart + i];
                    if (child._flex.PositionType == FlexPosition.Absolute && IsLeadingPosDefined(child, mainAxis))
                    {
                        if (performLayout)
                        {
                            child._fl.SetPos(Pos[(int)mainAxis],
                                LeadingPosition(child, mainAxis, availInnerMain) +
                                LeadingBorder(node, mainAxis) +
                                LeadingMargin(child, mainAxis, availInnerW));
                        }
                    }
                    else if (child._flex.PositionType == FlexPosition.Relative)
                    {
                        if (relPlaced > 0)
                            mainDim += betweenMainDim;
                        relPlaced++;

                        if (MarginLeadingValue(child, mainAxis).Unit == FlexUnit.Auto)
                            mainDim += remainingFree / autoMargins;

                        if (performLayout)
                            child._fl.AddPos(Pos[(int)mainAxis], mainDim);

                        if (MarginTrailingValue(child, mainAxis).Unit == FlexUnit.Auto)
                            mainDim += remainingFree / autoMargins;

                        if (canSkipFlex)
                        {
                            mainDim += MarginForAxis(child, mainAxis, availInnerW) + child._fl.ComputedFlexBasis;
                            crossDim = availInnerCross;
                        }
                        else
                        {
                            mainDim += DimWithMargin(child, mainAxis, availInnerW);
                            crossDim = FMax(crossDim, DimWithMargin(child, crossAxis, availInnerW));
                        }
                    }
                    else if (performLayout)
                    {
                        child._fl.AddPos(Pos[(int)mainAxis], LeadingBorder(node, mainAxis) + leadingMainDim);
                    }
                }

                mainDim += trailPadBorderMain;

                float containerCross = availInnerCross;
                if (measureModeCross == FlexMeasureMode.Undefined || measureModeCross == FlexMeasureMode.AtMost)
                {
                    containerCross = BoundAxis(node, crossAxis, crossDim + padBorderCross, crossAxisParentSize, parentWidth) - padBorderCross;
                }

                if (!isWrap && measureModeCross == FlexMeasureMode.Exactly)
                    crossDim = availInnerCross;

                crossDim = BoundAxis(node, crossAxis, crossDim + padBorderCross, crossAxisParentSize, parentWidth) - padBorderCross;

                // Coklu satirlar arasinda native crossGap ekle.
                if (lineCount > 0)
                    totalLineCross += crossGap;

                // ADIM 7: CAPRAZ EKSEN HIZALAMA
                if (performLayout)
                {
                    for (int i = startOfLine; i < endOfLine; i++)
                    {
                        var child = _childBuf[bufStart + i];
                        if (child._flex.PositionType == FlexPosition.Absolute)
                        {
                            float p = LeadingBorder(node, crossAxis) + LeadingMargin(child, crossAxis, availInnerW);
                            if (IsLeadingPosDefined(child, crossAxis))
                                p += LeadingPosition(child, crossAxis, availInnerCross);
                            child._fl.SetPos(Pos[(int)crossAxis], p);
                        }
                        else
                        {
                            float leadCross = leadPadBorderCross;
                            var alignItem = AlignItem(node, child);

                            if (alignItem == FlexAlign.Stretch &&
                                MarginLeadingValue(child, crossAxis).Unit != FlexUnit.Auto &&
                                MarginTrailingValue(child, crossAxis).Unit != FlexUnit.Auto)
                            {
                                if (!IsStyleDimDefined(child, crossAxis, availInnerCross))
                                {
                                    float cMain = child._fl.GetMeasured(Dim[(int)mainAxis]);
                                    float cCross = crossDim;
                                    if (!IsUndef(child._flex.AspectRatio))
                                    {
                                        cCross = MarginForAxis(child, crossAxis, availInnerW) +
                                                 (isMainAxisRow ? cMain / child._flex.AspectRatio : cMain * child._flex.AspectRatio);
                                    }
                                    cMain += MarginForAxis(child, mainAxis, availInnerW);

                                    var cmMode = FlexMeasureMode.Exactly;
                                    var ccMode = FlexMeasureMode.Exactly;
                                    ConstrainMaxSizeForMode(child, mainAxis, availInnerMain, availInnerW, ref cmMode, ref cMain);
                                    ConstrainMaxSizeForMode(child, crossAxis, availInnerCross, availInnerW, ref ccMode, ref cCross);

                                    float cw = isMainAxisRow ? cMain : cCross;
                                    float ch = isMainAxisRow ? cCross : cMain;

                                    LayoutNodeInternal(
                                        child, cw, ch, direction,
                                        IsUndef(cw) ? FlexMeasureMode.Undefined : FlexMeasureMode.Exactly,
                                        IsUndef(ch) ? FlexMeasureMode.Undefined : FlexMeasureMode.Exactly,
                                        availInnerW, availInnerH, performLayout: true);
                                }
                            }
                            else
                            {
                                float remCross = containerCross - DimWithMargin(child, crossAxis, availInnerW);
                                bool leadAuto = MarginLeadingValue(child, crossAxis).Unit == FlexUnit.Auto;
                                bool trailAuto = MarginTrailingValue(child, crossAxis).Unit == FlexUnit.Auto;

                                if (leadAuto && trailAuto) leadCross += FMax(0f, remCross * 0.5f);
                                else if (trailAuto) { }
                                else if (leadAuto) leadCross += FMax(0f, remCross);
                                else if (alignItem == FlexAlign.FlexStart) { }
                                else if (alignItem == FlexAlign.Center) leadCross += remCross * 0.5f;
                                else leadCross += remCross;
                            }

                            child._fl.AddPos(Pos[(int)crossAxis], totalLineCross + leadCross);
                        }
                    }
                }

                totalLineCross += crossDim;
                maxLineMain = FMax(maxLineMain, mainDim);
                lineCount++;
                startOfLine = endOfLine;
            }

            // ADIM 8: COKLU SATIR ICERIK HIZALAMA (ALIGN-CONTENT)
            if (performLayout && lineCount > 1 && !IsUndef(availInnerCross))
            {
                float remAlign = availInnerCross - totalLineCross;
                float crossDimLead = 0f;
                float currentLead = leadPadBorderCross;

                switch (node._flex.AlignContent)
                {
                    case FlexAlign.FlexEnd:
                        currentLead += remAlign;
                        break;
                    case FlexAlign.Center:
                        currentLead += remAlign * 0.5f;
                        break;
                    case FlexAlign.Stretch:
                        if (availInnerCross > totalLineCross)
                            crossDimLead = remAlign / lineCount;
                        break;
                    case FlexAlign.SpaceAround:
                        if (availInnerCross > totalLineCross)
                        {
                            currentLead += remAlign / (2f * lineCount);
                            crossDimLead = remAlign / lineCount;
                        }
                        else
                        {
                            currentLead += remAlign * 0.5f;
                        }
                        break;
                    case FlexAlign.SpaceBetween:
                        if (availInnerCross > totalLineCross)
                            crossDimLead = remAlign / (lineCount - 1);
                        break;
                }

                int endIdx = 0;
                for (int line = 0; line < lineCount; line++)
                {
                    int startIdx = endIdx;
                    float lineHeight = 0f;
                    int ii;
                    for (ii = startIdx; ii < childCount; ii++)
                    {
                        var child = _childBuf[bufStart + ii];
                        if (child._flex.PositionType == FlexPosition.Relative)
                        {
                            if (child._fl.LineIndex != line) break;
                            if (IsLayoutDimDefined(child, crossAxis))
                                lineHeight = FMax(lineHeight, DimWithMargin(child, crossAxis, availInnerW));
                        }
                    }
                    endIdx = ii;
                    lineHeight += crossDimLead;

                    for (ii = startIdx; ii < endIdx; ii++)
                    {
                        var child = _childBuf[bufStart + ii];
                        if (child._flex.PositionType != FlexPosition.Relative) continue;

                        switch (AlignItem(node, child))
                        {
                            case FlexAlign.FlexStart:
                                child._fl.SetPos(Pos[(int)crossAxis], currentLead + LeadingMargin(child, crossAxis, availInnerW));
                                break;
                            case FlexAlign.FlexEnd:
                                child._fl.SetPos(Pos[(int)crossAxis],
                                    currentLead + lineHeight - TrailingMargin(child, crossAxis, availInnerW) - child._fl.GetMeasured(Dim[(int)crossAxis]));
                                break;
                            case FlexAlign.Center:
                                float ch = child._fl.GetMeasured(Dim[(int)crossAxis]);
                                child._fl.SetPos(Pos[(int)crossAxis], currentLead + (lineHeight - ch) * 0.5f);
                                break;
                            case FlexAlign.Stretch:
                                child._fl.SetPos(Pos[(int)crossAxis], currentLead + LeadingMargin(child, crossAxis, availInnerW));
                                if (!IsStyleDimDefined(child, crossAxis, availInnerCross))
                                {
                                    float cw = isMainAxisRow
                                        ? child._fl.MeasuredWidth + MarginForAxis(child, mainAxis, availInnerW)
                                        : lineHeight;
                                    float che = isMainAxisRow
                                        ? lineHeight
                                        : child._fl.MeasuredHeight + MarginForAxis(child, mainAxis, availInnerW);

                                    if (!(FloatsEqual(cw, child._fl.MeasuredWidth) && FloatsEqual(che, child._fl.MeasuredHeight)))
                                    {
                                        LayoutNodeInternal(
                                            child, cw, che, direction,
                                            FlexMeasureMode.Exactly, FlexMeasureMode.Exactly,
                                            availInnerW, availInnerH, performLayout: true);
                                    }
                                }
                                break;
                        }
                    }

                    currentLead += lineHeight + crossGap;
                }
            }

            // ADIM 9: NIHAI BOYUTLAR
            node._fl.MeasuredWidth = BoundAxis(node, FlexDirection.Row, availableWidth - marginRow, parentWidth, parentWidth);
            node._fl.MeasuredHeight = BoundAxis(node, FlexDirection.Column, availableHeight - marginCol, parentHeight, parentWidth);

            bool scroll = IsScrollOverflow(node);
            if (measureModeMain == FlexMeasureMode.Undefined || (!scroll && measureModeMain == FlexMeasureMode.AtMost))
            {
                node._fl.SetMeasured(Dim[(int)mainAxis], BoundAxis(node, mainAxis, maxLineMain, mainAxisParentSize, parentWidth));
            }
            else if (measureModeMain == FlexMeasureMode.AtMost && scroll)
            {
                node._fl.SetMeasured(Dim[(int)mainAxis], FMax(
                    FMin(availInnerMain + padBorderMain, BoundAxisMinMax(node, mainAxis, maxLineMain, mainAxisParentSize, parentWidth)),
                    padBorderMain));
            }

            if (measureModeCross == FlexMeasureMode.Undefined || (!scroll && measureModeCross == FlexMeasureMode.AtMost))
            {
                node._fl.SetMeasured(Dim[(int)crossAxis], BoundAxis(node, crossAxis, totalLineCross + padBorderCross, crossAxisParentSize, parentWidth));
            }
            else if (measureModeCross == FlexMeasureMode.AtMost && scroll)
            {
                node._fl.SetMeasured(Dim[(int)crossAxis], FMax(
                    FMin(availInnerCross + padBorderCross, BoundAxisMinMax(node, crossAxis, totalLineCross + padBorderCross, crossAxisParentSize, parentWidth)),
                    padBorderCross));
            }

            if (performLayout && node._flex.Wrap == FlexWrap.WrapReverse)
            {
                float nodeCross = node._fl.GetMeasured(Dim[(int)crossAxis]);
                for (int i = 0; i < childCount; i++)
                {
                    var child = _childBuf[bufStart + i];
                    if (child._flex.PositionType == FlexPosition.Relative)
                    {
                        child._fl.SetPos(Pos[(int)crossAxis],
                            nodeCross - child._fl.GetPos(Pos[(int)crossAxis]) - child._fl.GetMeasured(Dim[(int)crossAxis]));
                    }
                }
            }

            if (performLayout)
            {
                // ADIM 10: POSITION:ABSOLUTE COCUKLAR (CSS standardi: containing block = padding-box)
                float padBoxW = FMax(0f, node._fl.MeasuredWidth - LeadingBorder(node, FlexDirection.Row) - TrailingBorder(node, FlexDirection.Row));
                float padBoxH = FMax(0f, node._fl.MeasuredHeight - LeadingBorder(node, FlexDirection.Column) - TrailingBorder(node, FlexDirection.Column));
                var absMode = isMainAxisRow ? measureModeMain : measureModeCross;
                for (curAbsolute = firstAbsolute; curAbsolute != null; curAbsolute = curAbsolute._fl.NextChild)
                    AbsoluteLayoutChild(node, curAbsolute, padBoxW, absMode, padBoxH, direction);

                // ADIM 11: REVERSE EKSEN TRAILING POZISYONLARI
                bool needsMainTrail = mainAxis == FlexDirection.RowReverse || mainAxis == FlexDirection.ColumnReverse;
                bool needsCrossTrail = crossAxis == FlexDirection.RowReverse || crossAxis == FlexDirection.ColumnReverse;
                if (needsMainTrail || needsCrossTrail)
                {
                    for (int i = 0; i < childCount; i++)
                    {
                        var child = _childBuf[bufStart + i];
                        if (needsMainTrail) SetChildTrailingPosition(node, child, mainAxis);
                        if (needsCrossTrail) SetChildTrailingPosition(node, child, crossAxis);
                    }
                }
            }
        }
        finally
        {
            _bufTop = bufStart;
        }
    }

    static bool SizeIsExactAndMatches(FlexMeasureMode mode, float size, float lastComputed)
        => mode == FlexMeasureMode.Exactly && FloatsEqual(size, lastComputed);

    static bool OldSizeUnspecifiedAndFits(FlexMeasureMode mode, float size, FlexMeasureMode lastMode, float lastComputed)
        => mode == FlexMeasureMode.AtMost && lastMode == FlexMeasureMode.Undefined &&
           (size >= lastComputed || FloatsEqual(size, lastComputed));

    static bool NewSizeStricterAndValid(FlexMeasureMode mode, float size, FlexMeasureMode lastMode, float lastSize, float lastComputed)
        => lastMode == FlexMeasureMode.AtMost && mode == FlexMeasureMode.AtMost &&
           lastSize > size && (lastComputed <= size || FloatsEqual(size, lastComputed));

    static bool CanUseCachedMeasurement(
        FlexMeasureMode wMode, float w, FlexMeasureMode hMode, float h,
        in FlexCachedMeasurement c, float marginRow, float marginCol)
    {
        if (c.ComputedHeight < 0f || c.ComputedWidth < 0f) return false;

        bool wOk = (c.WidthMeasureMode == wMode && FloatsEqual(c.AvailableWidth, w)) ||
                   SizeIsExactAndMatches(wMode, w - marginRow, c.ComputedWidth) ||
                   OldSizeUnspecifiedAndFits(wMode, w - marginRow, c.WidthMeasureMode, c.ComputedWidth) ||
                   NewSizeStricterAndValid(wMode, w - marginRow, c.WidthMeasureMode, c.AvailableWidth, c.ComputedWidth);

        bool hOk = (c.HeightMeasureMode == hMode && FloatsEqual(c.AvailableHeight, h)) ||
                   SizeIsExactAndMatches(hMode, h - marginCol, c.ComputedHeight) ||
                   OldSizeUnspecifiedAndFits(hMode, h - marginCol, c.HeightMeasureMode, c.ComputedHeight) ||
                   NewSizeStricterAndValid(hMode, h - marginCol, c.HeightMeasureMode, c.AvailableHeight, c.ComputedHeight);

        return wOk && hOk;
    }

    static bool LayoutNodeInternal(
        LayoutBox node,
        float availableWidth, float availableHeight,
        FlexTextDirection parentDirection,
        FlexMeasureMode widthMode, FlexMeasureMode heightMode,
        float parentWidth, float parentHeight,
        bool performLayout)
    {
        bool needVisit = (node._dirty && node._fl.GenerationCount != _generationCount) ||
                         node._fl.LastParentDirection != parentDirection;

        if (needVisit)
        {
            node._fl.NextCacheIndex = 0;
            node._fl.CachedLayout = FlexCachedMeasurement.Empty;
        }

        bool hitCache = false;
        float cachedW = 0f, cachedH = 0f;

        if (node.HasIntrinsicMeasure)
        {
            float marRow = MarginForAxis(node, FlexDirection.Row, parentWidth);
            float marCol = MarginForAxis(node, FlexDirection.Column, parentWidth);

            if (CanUseCachedMeasurement(widthMode, availableWidth, heightMode, availableHeight, in node._fl.CachedLayout, marRow, marCol))
            {
                hitCache = true;
                cachedW = node._fl.CachedLayout.ComputedWidth;
                cachedH = node._fl.CachedLayout.ComputedHeight;
            }
            else
            {
                for (int i = 0; i < node._fl.NextCacheIndex; i++)
                {
                    var slot = node._fl.GetCacheSlot(i);
                    if (CanUseCachedMeasurement(widthMode, availableWidth, heightMode, availableHeight, in slot, marRow, marCol))
                    {
                        hitCache = true;
                        cachedW = slot.ComputedWidth;
                        cachedH = slot.ComputedHeight;
                        break;
                    }
                }
            }
        }
        else if (performLayout)
        {
            ref var cl = ref node._fl.CachedLayout;
            if (FloatsEqual(cl.AvailableWidth, availableWidth) &&
                FloatsEqual(cl.AvailableHeight, availableHeight) &&
                cl.WidthMeasureMode == widthMode &&
                cl.HeightMeasureMode == heightMode)
            {
                hitCache = true;
                cachedW = cl.ComputedWidth;
                cachedH = cl.ComputedHeight;
            }
        }
        else
        {
            for (int i = 0; i < node._fl.NextCacheIndex; i++)
            {
                var slot = node._fl.GetCacheSlot(i);
                if (FloatsEqual(slot.AvailableWidth, availableWidth) &&
                    FloatsEqual(slot.AvailableHeight, availableHeight) &&
                    slot.WidthMeasureMode == widthMode &&
                    slot.HeightMeasureMode == heightMode)
                {
                    hitCache = true;
                    cachedW = slot.ComputedWidth;
                    cachedH = slot.ComputedHeight;
                    break;
                }
            }
        }

        if (!needVisit && hitCache)
        {
            node._fl.MeasuredWidth = cachedW;
            node._fl.MeasuredHeight = cachedH;
        }
        else
        {
            LayoutImpl(
                node, availableWidth, availableHeight, parentDirection,
                widthMode, heightMode, parentWidth, parentHeight, performLayout);

            node._fl.LastParentDirection = parentDirection;

            if (!hitCache)
            {
                if (performLayout)
                {
                    node._fl.CachedLayout = new FlexCachedMeasurement
                    {
                        AvailableWidth = availableWidth,
                        AvailableHeight = availableHeight,
                        WidthMeasureMode = widthMode,
                        HeightMeasureMode = heightMode,
                        ComputedWidth = node._fl.MeasuredWidth,
                        ComputedHeight = node._fl.MeasuredHeight,
                    };
                }
                else
                {
                    if (node._fl.NextCacheIndex >= 4)
                        node._fl.NextCacheIndex = 0;
                    node._fl.SetCacheSlot(node._fl.NextCacheIndex++, new FlexCachedMeasurement
                    {
                        AvailableWidth = availableWidth,
                        AvailableHeight = availableHeight,
                        WidthMeasureMode = widthMode,
                        HeightMeasureMode = heightMode,
                        ComputedWidth = node._fl.MeasuredWidth,
                        ComputedHeight = node._fl.MeasuredHeight,
                    });
                }
            }
        }

        if (performLayout)
        {
            node._fl.DimWidth = node._fl.MeasuredWidth;
            node._fl.DimHeight = node._fl.MeasuredHeight;
            node._dirty = false;
        }

        node._fl.GenerationCount = _generationCount;
        return needVisit || !hitCache;
    }

    static void CalcStartWidth(LayoutBox node, float parentWidth, out float outW, out FlexMeasureMode outMode)
    {
        if (IsStyleDimDefined(node, FlexDirection.Row, parentWidth))
        {
            outW = ResolveDim(node, node._fl.ResolvedWidth, FlexDirection.Row, parentWidth, parentWidth) + MarginForAxis(node, FlexDirection.Row, parentWidth);
            outMode = FlexMeasureMode.Exactly;
            return;
        }
        float maxW = ResolveDim(node, node._flex.MaxWidth, FlexDirection.Row, parentWidth, parentWidth);
        if (!IsUndef(maxW) && maxW >= 0f)
        {
            outW = maxW;
            outMode = FlexMeasureMode.AtMost;
            return;
        }
        outW = parentWidth;
        outMode = IsUndef(parentWidth) ? FlexMeasureMode.Undefined : FlexMeasureMode.Exactly;
    }

    static void CalcStartHeight(LayoutBox node, float parentWidth, float parentHeight, out float outH, out FlexMeasureMode outMode)
    {
        if (IsStyleDimDefined(node, FlexDirection.Column, parentHeight))
        {
            outH = ResolveDim(node, node._fl.ResolvedHeight, FlexDirection.Column, parentHeight, parentWidth) + MarginForAxis(node, FlexDirection.Column, parentWidth);
            outMode = FlexMeasureMode.Exactly;
            return;
        }
        float maxH = ResolveDim(node, node._flex.MaxHeight, FlexDirection.Column, parentHeight, parentWidth);
        if (!IsUndef(maxH) && maxH >= 0f)
        {
            outH = maxH;
            outMode = FlexMeasureMode.AtMost;
            return;
        }
        outH = parentHeight;
        outMode = IsUndef(parentHeight) ? FlexMeasureMode.Undefined : FlexMeasureMode.Exactly;
    }
}
