using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static MiyaMotion.Tokens;
namespace MiyaMotion;

public partial class Host
{
    void Menu(ComboBox menu)
    {
        var phase = new Axis();
        var arrow = new RotateTransform();
        var icon = ((Grid)menu.Template.FindName("Root", menu)).Children.OfType<MiyaIsland.Controls.IconView>().Single();
        var original = icon.RenderTransform;
        icon.RenderTransform = arrow;
        cleanup.Add(() => icon.RenderTransform = original);

        var flow = new Flow();
        var scale = new ScaleTransform();
        var move = new TranslateTransform();
        var glass = (Grid)menu.Template.FindName("PopupGlass", menu);
        glass.RenderTransform = new TransformGroup { Children = { scale, move } };
        var content = menu.Template.FindName("PopupContent", menu) as FrameworkElement;
        if (content is not null) content.RenderTransform = move;
        var scroll = menu.Template.FindName("PopupScroll", menu) as ScrollViewer;
        var itemsPresenter = menu.Template.FindName("ItemsPresenter", menu) as ItemsPresenter;

        var rows = new List<(FrameworkElement view, Axis a, TranslateTransform shift)>();
        bool populated = false;

        void ClearRows()
        {
            foreach (var row in rows)
            {
                row.view.Opacity = 1;
                row.view.ClearValue(UIElement.RenderTransformProperty);
            }
            rows.Clear();
            if (content is not null) content.Opacity = 1;
        }

        void Clear()
        {
            ClearRows();
            populated = false;
        }

        List<ComboBoxItem> CollectVisibleItems()
        {
            var found = new List<(int Index, ComboBoxItem Item)>();
            var seen = new HashSet<ComboBoxItem>();

            void CollectFromVisual(DependencyObject? node)
            {
                if (node is null) return;
                if (node is ComboBoxItem cbi)
                {
                    if (seen.Add(cbi))
                    {
                        int idx = menu.ItemContainerGenerator.IndexFromContainer(cbi);
                        found.Add((idx >= 0 ? idx : found.Count, cbi));
                    }
                    return;
                }
                int count = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < count; i++) CollectFromVisual(VisualTreeHelper.GetChild(node, i));
            }

            if (itemsPresenter is not null) CollectFromVisual(itemsPresenter);
            if (found.Count == 0)
            {
                int scan = Math.Min(menu.Items.Count, 24);
                for (int i = 0; i < scan; i++)
                {
                    if (menu.ItemContainerGenerator.ContainerFromIndex(i) is ComboBoxItem item && seen.Add(item))
                        found.Add((i, item));
                }
            }

            found.Sort((a, b) => a.Index.CompareTo(b.Index));
            var ordered = found.Select(x => x.Item).ToList();
            if (ordered.Count == 0) return ordered;

            if (scroll is not null && scroll.ViewportHeight > 1)
            {
                var inView = new List<ComboBoxItem>();
                foreach (var item in ordered)
                {
                    if (item.ActualHeight <= 0 || !item.IsDescendantOf(scroll)) continue;
                    var top = item.TranslatePoint(new Point(0, 0), scroll).Y;
                    if (top + item.ActualHeight > -2 && top < scroll.ViewportHeight + 28)
                        inView.Add(item);
                }
                if (inView.Count > 0) return inView;
            }

            return ordered;
        }

        void Populate()
        {
            if (!menu.IsDropDownOpen || !Kinetic || populated) return;
            var visible = CollectVisibleItems();
            if (visible.Count == 0) return;

            populated = true;
            if (content is not null) content.Opacity = 1;

            // 首项留出 24ms 缓冲等待 Popup 玻璃层开始展开，避免弹窗创建首帧吃掉开头动画；
            // 长列表按可见行数动态压缩步长，让首行到尾行全部连贯错峰入场，不再截断或堆叠。
            const double baseDelayMs = 24;
            double stepMs = visible.Count <= 5
                ? tune.Stagger
                : Math.Max(18, Math.Min(tune.Stagger, 260.0 / Math.Max(1, visible.Count - 1)));

            for (int i = 0; i < visible.Count; i++)
            {
                var item = visible[i];
                item.ApplyTemplate();
                var view = item.Template?.FindName("Root", item) as FrameworkElement ?? item;
                var a = new Axis();
                a.Aim(1, baseDelayMs + i * stepMs);
                var shift = new TranslateTransform(0, -6);
                view.RenderTransform = shift;
                view.Opacity = 0;
                rows.Add((view, a, shift));
            }
            frames.Prime();
        }

        ScrollChangedEventHandler scrolled = (_, e) =>
        {
            if (Math.Abs(e.VerticalChange) <= 0.1) return;
            // 打开瞬间若列表自动滚动到当前选中项，重新捕获当前视口内的可见行；
            // 展开后用户手动滚动时则立即释放变换，避免虚拟化复用带入半透明状态。
            if (menu.IsDropDownOpen && phase.X <= 0.25) { Clear(); Populate(); }
            else if (rows.Count > 0) ClearRows();
        };
        if (scroll is not null) scroll.ScrollChanged += scrolled;

        EventHandler opened = (_, _) =>
        {
            Clear();
            if (!Kinetic) { arrow.Angle = 180; return; }
            if (content is not null) content.Opacity = 0;
            phase.Snap(0);
            flow.Reset();
            scale.ScaleY = .90;
            move.Y = -5;
            phase.Aim(1);
            Populate();
            frames.Prime();
            frames.Wake();
        };
        EventHandler closed = (_, _) =>
        {
            Clear();
            if (!Kinetic) arrow.Angle = 0;
            phase.Aim(0);
            if (phase.Active) { frames.Prime(); frames.Wake(); }
        };

        menu.DropDownOpened += opened;
        menu.DropDownClosed += closed;
        cleanup.Add(() =>
        {
            menu.DropDownOpened -= opened;
            menu.DropDownClosed -= closed;
            if (scroll is not null) scroll.ScrollChanged -= scrolled;
            Clear();
            if (content is not null) content.ClearValue(UIElement.RenderTransformProperty);
            scale.ScaleX = scale.ScaleY = 1;
            move.Y = 0;
        });

        frames.Add(dt =>
        {
            if (!Kinetic)
            {
                arrow.Angle = menu.IsDropDownOpen ? 180 : 0;
                Clear();
                phase.Snap(0);
                flow.Reset();
                scale.ScaleX = scale.ScaleY = 1;
                move.Y = 0;
                return false;
            }
            if (menu.IsDropDownOpen && !populated)
            {
                Populate();
                if (!populated && phase.X > 0.65 && content is not null) content.Opacity = 1;
            }
            flow.Follow(phase, dt, MenuTime, .98, 1, 8, tune);
            var f = flow.State;
            arrow.Angle = 180 * Unit(phase.X) + tune.Flex * 5 * f.Acceleration;
            scale.ScaleX = 1 - .022 * f.Energy;
            scale.ScaleY = 1 + .022 * f.Front - .014 * f.Tail - .10 * (1 - Unit(phase.X));
            move.Y = -5 * (1 - Unit(phase.X)) - 2 * f.Tail;

            bool live = phase.Active || flow.Active;
            bool anyRowActive = false;
            foreach (var row in rows)
            {
                row.a.Step(dt, MenuTime, 1);
                double o = Unit(row.a.X);
                row.view.Opacity = o;
                row.shift.Y = Math.Round(-6 * (1 - o));
                anyRowActive |= row.a.Active;
            }
            if (rows.Count > 0 && !anyRowActive) ClearRows();
            return live || anyRowActive;
        });
    }
}
