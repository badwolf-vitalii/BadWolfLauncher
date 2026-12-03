using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BadWolfLauncher.ViewModels;

namespace BadWolfLauncher.Controls;

// The existing flattened, depth-first list remains the single source of
// selection, order, and drag/drop identity. Only its visual layout changes.
public sealed class AdaptiveLibraryPanel : Panel
{
    internal const double MinimumCardWidth = 232;
    internal const double CardHeight = 84;
    internal const double GroupHeight = 48;
    internal const double Gap = 10;
    private const double IndentStep = 22;
    private const double InfiniteWidthFallback = 960;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? InfiniteWidthFallback : Math.Max(0, availableSize.Width);
        var slots = CalculateSlots(width, DescribeChildren());
        for (var i = 0; i < InternalChildren.Count; i++)
            InternalChildren[i].Measure(slots[i].Size);
        return new Size(width, TotalHeight(slots));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var slots = CalculateSlots(Math.Max(0, finalSize.Width), DescribeChildren());
        for (var i = 0; i < InternalChildren.Count; i++)
            InternalChildren[i].Arrange(slots[i]);
        return finalSize;
    }

    internal readonly record struct ItemLayout(bool IsGroup, int Depth, Guid? ParentId);

    private ItemLayout[] DescribeChildren()
    {
        var items = new ItemLayout[InternalChildren.Count];
        for (var i = 0; i < items.Length; i++)
            if (InternalChildren[i] is FrameworkElement { DataContext: TreeRowViewModel row })
                items[i] = new ItemLayout(row.IsGroup, row.Depth, row.Item.ParentId);
        return items;
    }

    internal static Rect[] CalculateSlots(double width, IReadOnlyList<ItemLayout> items)
    {
        var result = new Rect[items.Count];
        var y = 0d;
        var index = 0;
        while (index < items.Count)
        {
            var item = items[index];
            // Deep nesting must never squeeze a card to zero width.
            var indent = Math.Min(Math.Max(0, item.Depth) * IndentStep, Math.Max(0, width - MinimumCardWidth));
            indent = Math.Min(indent, width / 3);
            var usable = Math.Max(0, width - indent);
            if (item.IsGroup)
            {
                result[index++] = new Rect(indent, y, usable, GroupHeight);
                y += GroupHeight + Gap;
                continue;
            }

            var columns = Math.Max(1, (int)Math.Floor((usable + Gap) / (MinimumCardWidth + Gap)));
            var cardWidth = Math.Max(0, (usable - (columns - 1) * Gap) / columns);
            var column = 0;
            // Do not mix shortcuts from different parents on a line; a group
            // heading or a return from a nested group always starts a new row.
            while (index < items.Count && !items[index].IsGroup &&
                   items[index].Depth == item.Depth && items[index].ParentId == item.ParentId)
            {
                result[index++] = new Rect(indent + column * (cardWidth + Gap), y, cardWidth, CardHeight);
                if (++column == columns)
                {
                    column = 0;
                    y += CardHeight + Gap;
                }
            }
            if (column != 0) y += CardHeight + Gap;
        }
        return result;
    }

    // The caller supplies only visible shortcut cards, not group headers.
    // Horizontal movement stays within the current visual row. Vertical
    // movement picks the nearest row, then the closest horizontal center.
    internal static int FindAdjacentCard(IReadOnlyList<Rect> slots, int current, Key direction)
    {
        if (current < 0 || current >= slots.Count ||
            direction is not (Key.Up or Key.Down or Key.Left or Key.Right))
            return -1;

        var origin = slots[current];
        if (origin.IsEmpty || origin.Width <= 0 || origin.Height <= 0) return -1;
        const double tolerance = 0.5;
        var originX = origin.Left + origin.Width / 2;
        var vertical = direction is Key.Up or Key.Down;
        var best = -1;
        var bestPrimary = double.PositiveInfinity;
        var bestSecondary = double.PositiveInfinity;

        for (var index = 0; index < slots.Count; index++)
        {
            if (index == current) continue;
            var slot = slots[index];
            if (slot.IsEmpty || slot.Width <= 0 || slot.Height <= 0) continue;
            var dy = slot.Top - origin.Top;
            var dx = slot.Left + slot.Width / 2 - originX;
            if (vertical)
            {
                if (direction == Key.Down ? dy <= tolerance : dy >= -tolerance) continue;
            }
            else
            {
                if (Math.Abs(dy) > tolerance ||
                    (direction == Key.Right ? dx <= tolerance : dx >= -tolerance)) continue;
            }

            var primary = Math.Abs(vertical ? dy : dx);
            var secondary = Math.Abs(vertical ? dx : dy);
            if (primary < bestPrimary - tolerance ||
                (Math.Abs(primary - bestPrimary) <= tolerance && secondary < bestSecondary - tolerance))
            {
                best = index;
                bestPrimary = primary;
                bestSecondary = secondary;
            }
        }
        return best;
    }

    private static double TotalHeight(Rect[] slots) => slots.Length == 0 ? 0 : slots[^1].Bottom;
}
