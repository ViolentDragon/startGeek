using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Navigation;

namespace Qige
{
    internal sealed class IslandWidgets : IDisposable
    {
        private readonly FrameworkElement slot, weather, todo, news;
        private readonly TextBox input;
        private readonly ItemsControl todoItems, newsItems;
        private readonly TextBlock todoCount, newsStatus;
        private readonly Button refresh;
        private readonly Func<List<IslandTodo>,bool> saveTodos;
        private readonly Func<CancellationToken,Task<List<IslandHeadline>>> readNews;
        private List<IslandTodo> todos = new List<IslandTodo>();
        private CancellationTokenSource pending;
        private DateTime nextNews;
        public IslandWidget Mode { get; private set; }
        public bool EditingTodo { get { return input.IsVisible && input.IsKeyboardFocusWithin; } }

        public IslandWidgets(Window window,Func<List<IslandTodo>,bool> saveTodos,Func<CancellationToken,Task<List<IslandHeadline>>> readNews)
        {
            this.saveTodos = saveTodos;
            this.readNews = readNews ?? IslandNews.Latest;
            slot = (FrameworkElement)window.FindName("IslandWidgetSlot");
            weather = (FrameworkElement)window.FindName("IslandWeatherPanel");
            todo = (FrameworkElement)window.FindName("IslandTodoPanel");
            news = (FrameworkElement)window.FindName("IslandNewsPanel");
            input = (TextBox)window.FindName("TodoInput");
            todoItems = (ItemsControl)window.FindName("TodoItems");
            todoCount = (TextBlock)window.FindName("TodoCount");
            newsItems = (ItemsControl)window.FindName("NewsItems");
            newsStatus = (TextBlock)window.FindName("NewsStatus");
            refresh = (Button)window.FindName("RefreshNews");
            var add = (Button)window.FindName("AddTodo");
            input.TextChanged += (s,e) => add.IsEnabled = !String.IsNullOrWhiteSpace(input.Text);
            input.KeyDown += (s,e) => { if (e.Key == Key.Enter) { e.Handled = true; AddTodo(); } };
            add.Click += (s,e) => AddTodo();
            todoItems.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler(ChangeTodo));
            newsItems.AddHandler(Hyperlink.RequestNavigateEvent,new RequestNavigateEventHandler(OpenHeadline));
            refresh.Click += (s,e) => RefreshNews(true);
            news.IsVisibleChanged += (s,e) => { if (news.IsVisible) RefreshNews(false); else CancelNews(); };
        }

        public void Apply(Preferences settings)
        {
            Mode = settings.EffectiveWidget;
            todos = (settings.IslandTodos ?? new List<IslandTodo>()).Where(item => item != null && !String.IsNullOrWhiteSpace(item.Text)).ToList();
            ShowTodos();
            slot.Visibility = Mode == IslandWidget.Off ? Visibility.Collapsed : Visibility.Visible;
            weather.Visibility = Mode == IslandWidget.Weather ? Visibility.Visible : Visibility.Collapsed;
            todo.Visibility = Mode == IslandWidget.Todos ? Visibility.Visible : Visibility.Collapsed;
            news.Visibility = Mode == IslandWidget.News ? Visibility.Visible : Visibility.Collapsed;
        }

        private void AddTodo()
        {
            string text = input.Text.Trim();
            if (text.Length == 0) return;
            var updated = new List<IslandTodo>(todos);
            updated.Insert(0,new IslandTodo { Text = text });
            if (CommitTodos(updated)) input.Clear();
        }

        private void ChangeTodo(object sender,RoutedEventArgs args)
        {
            var button = args.OriginalSource as ButtonBase;
            var item = button == null ? null : button.DataContext as IslandTodo;
            int index = todos.IndexOf(item);
            if (index < 0) return;
            var updated = new List<IslandTodo>(todos);
            if (button is CheckBox) updated[index] = new IslandTodo { Text = item.Text, Done = !item.Done };
            else updated.RemoveAt(index);
            CommitTodos(updated);
        }

        private bool CommitTodos(List<IslandTodo> updated)
        {
            bool saved = saveTodos != null && saveTodos(updated);
            if (saved) todos = updated;
            ShowTodos();
            if (!saved) todoCount.Text = "保存失败，请重试";
            return saved;
        }

        private void ShowTodos()
        {
            todoItems.ItemsSource = todos.ToArray();
            todoCount.Text = todos.Count == 0 ? "暂无待办" : (todos.Count(item => !item.Done) + " 项待完成");
        }

        private void OpenHeadline(object sender,RequestNavigateEventArgs args)
        {
            args.Handled = true;
            if (args.Uri == null || !args.Uri.IsAbsoluteUri ||
                (args.Uri.Scheme != Uri.UriSchemeHttps && args.Uri.Scheme != Uri.UriSchemeHttp)) return;
            try { Process.Start(new ProcessStartInfo(args.Uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception) { SetNewsStatus("无法打开默认浏览器"); }
        }

        private void SetNewsStatus(string message)
        {
            newsStatus.Text = message;
            newsStatus.Visibility = String.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void RefreshNews(bool force)
        {
            if (!news.IsVisible || pending != null || (!force && DateTime.UtcNow < nextNews)) return;
            var request = new CancellationTokenSource();
            pending = request;
            refresh.IsEnabled = false;
            SetNewsStatus("正在更新…");
            try
            {
                var headlines = await readNews(request.Token);
                if (request.IsCancellationRequested) return;
                newsItems.ItemsSource = headlines;
                SetNewsStatus(headlines.Count == 0 ? "暂无新闻" : null);
                nextNews = DateTime.UtcNow.AddMinutes(10);
            }
            catch (Exception)
            {
                if (request.IsCancellationRequested) return;
                SetNewsStatus("更新失败，可点击刷新重试");
                nextNews = DateTime.UtcNow.AddMinutes(1);
            }
            finally
            {
                if (pending == request) { pending = null; refresh.IsEnabled = true; }
                request.Dispose();
            }
        }

        private void CancelNews()
        {
            if (pending == null) return;
            pending.Cancel();
            pending = null;
            nextNews = DateTime.MinValue;
            refresh.IsEnabled = true;
        }

        public void Dispose() { CancelNews(); }
    }
}
