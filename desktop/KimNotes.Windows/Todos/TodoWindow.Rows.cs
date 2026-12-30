using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using KimNotes.utils;
using static KimNotes.Windows.Todos.TodoAppearance;

namespace KimNotes.Windows.Todos
{
    internal sealed partial class TodoWindow
    {
        // Keep the whole ordering available for search and reminders. WPF measures
        // variable-height cards in pixels and requests only the nearby controls.
        private sealed class TodoRows : ItemsControl
        {
            private TodoWindow owner;
            private readonly VirtualizingStackPanel panel;
            internal ScrollViewer Viewport { get; }

            internal TodoRows(TodoWindow owner)
            {
                this.owner = owner;
                Focusable = false;
                VirtualizingPanel.SetIsVirtualizing(this, true);
                VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
                VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel);
                VirtualizingPanel.SetCacheLengthUnit(this, VirtualizationCacheLengthUnit.Item);
                VirtualizingPanel.SetCacheLength(this, new VirtualizationCacheLength(4));

                var scroll = new FrameworkElementFactory(typeof(ScrollViewer), "Viewport");
                scroll.SetValue(ScrollViewer.CanContentScrollProperty, true);
                scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
                scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
                var rows = new FrameworkElementFactory(typeof(VirtualizingStackPanel), "Rows");
                rows.SetValue(Panel.IsItemsHostProperty, true);
                scroll.AppendChild(rows);
                Template = new ControlTemplate(typeof(ItemsControl)) { VisualTree = scroll };
                ApplyTemplate();
                Viewport = (ScrollViewer)Template.FindName("Viewport", this);
                panel = (VirtualizingStackPanel)Template.FindName("Rows", this);
            }

            // Headers, empty states and cards all use the same recyclable host.
            protected override bool IsItemItsOwnContainerOverride(object item) => false;
            protected override DependencyObject GetContainerForItemOverride() => new ContentPresenter();

            protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
            {
                var currentOwner = owner;
                ((ContentPresenter)element).Content = item switch
                {
                    TodoItem todo when currentOwner != null => currentOwner.CreateCard(todo),
                    GroupHeaderRow header when currentOwner != null => currentOwner.BuildGroupHeader(header),
                    EmptyStateRow empty => EmptyState(empty.Label),
                    _ => item
                };
            }

            protected override void ClearContainerForItemOverride(DependencyObject element, object item)
            {
                var host = (ContentPresenter)element;
                if (item is TodoItem todo && host.Content is TodoCard card) owner?.ReleaseCard(todo.Id, card);
                host.Content = null;
            }

            internal void Detach() => owner = null;

            internal void Reveal(int id)
            {
                UpdateLayout();
                for (int i = 0; i < Items.Count; i++)
                    if (Items[i] is TodoItem todo && todo.Id == id)
                    {
                        panel.BringIndexIntoViewPublic(i);
                        return;
                    }
            }
        }
    }
}
