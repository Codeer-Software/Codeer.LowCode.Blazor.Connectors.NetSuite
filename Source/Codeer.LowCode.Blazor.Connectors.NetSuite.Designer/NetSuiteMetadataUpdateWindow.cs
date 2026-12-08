using Codeer.LowCode.Blazor.Connectors.NetSuite.Server;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Designer
{
    /// <summary>
    /// メタ情報の更新の進み具合を出す画面 (モーダル)。開くと更新を始め、終わる (成功・失敗・中止) と自分で閉じる。
    /// 出すのは、読み終えたレコード種別の数と名前。中止はボタンか閉じる操作 (送った要求の応答を待ってから閉じる)。
    /// </summary>
    class NetSuiteMetadataUpdateWindow : Window
    {
        readonly List<NetSuiteConnection> _connections;
        readonly string _projectDirectory;
        readonly bool _isJapanese;
        readonly CancellationTokenSource _cancellation = new();
        readonly TextBlock _message = new() { Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
        readonly ProgressBar _bar = new() { Height = 18, IsIndeterminate = true };
        readonly ListBox _log = new() { Margin = new Thickness(0, 8, 0, 8) };
        readonly Button _cancel = new() { MinWidth = 96, Padding = new Thickness(12, 4, 12, 4), HorizontalAlignment = HorizontalAlignment.Right };
        bool _finished;

        /// <summary>ファイルを書き換え終えたデータソースの数。</summary>
        public int UpdatedCount { get; private set; }

        public bool IsCanceled { get; private set; }

        /// <summary>更新が失敗したときのエラー。</summary>
        public Exception? Error { get; private set; }

        public NetSuiteMetadataUpdateWindow(List<NetSuiteConnection> connections, string projectDirectory, bool isJapanese)
        {
            _connections = connections;
            _projectDirectory = projectDirectory;
            _isJapanese = isJapanese;

            Title = isJapanese ? "NetSuite のメタ情報を更新" : "Update NetSuite Metadata";
            Width = 520;
            Height = 420;
            MinWidth = 360;
            MinHeight = 240;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var owner = Application.Current?.MainWindow;
            if (owner != null && owner.IsVisible) Owner = owner;

            _message.Text = isJapanese ? "レコード種別の一覧を読んでいます..." : "Reading the list of record types...";
            _cancel.Content = isJapanese ? "キャンセル" : "Cancel";
            _cancel.Click += (_, _) => Cancel();

            var panel = new DockPanel { Margin = new Thickness(12) };
            DockPanel.SetDock(_message, Dock.Top);
            DockPanel.SetDock(_bar, Dock.Top);
            DockPanel.SetDock(_cancel, Dock.Bottom);
            panel.Children.Add(_message);
            panel.Children.Add(_bar);
            panel.Children.Add(_cancel);
            panel.Children.Add(_log);
            Content = panel;

            Loaded += async (_, _) => await RunAsync();
        }

        async Task RunAsync()
        {
            //Progress は作ったスレッド (画面) で知らせを受ける
            var progress = new Progress<NetSuiteMetadataProgress>(Show);
            try
            {
                foreach (var connection in _connections)
                {
                    //画面のスレッドを通信の続きに使わない
                    await Task.Run(() => NetSuiteMetadataFile.UpdateAsync(connection, _projectDirectory, progress, _cancellation.Token));
                    UpdatedCount++;
                }
            }
            catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
            {
                IsCanceled = true;
            }
            catch (Exception e)
            {
                Error = e;
            }
            _finished = true;
            Close();
        }

        void Show(NetSuiteMetadataProgress progress)
        {
            if (_finished) return;
            _bar.IsIndeterminate = false;
            _bar.Maximum = Math.Max(progress.Total, 1);
            _bar.Value = progress.Completed;
            if (!_cancellation.IsCancellationRequested)
            {
                _message.Text = progress.IsCheckingFields
                    ? _isJapanese
                        ? $"{progress.DataSourceName}: 項目を SuiteQL で確かめています ({progress.Completed} / {progress.Total})"
                        : $"{progress.DataSourceName}: Checking the fields with SuiteQL ({progress.Completed} / {progress.Total})"
                    : _isJapanese
                        ? $"{progress.DataSourceName}: レコード種別を読んでいます ({progress.Completed} / {progress.Total})"
                        : $"{progress.DataSourceName}: Reading record types ({progress.Completed} / {progress.Total})";
            }
            if (progress.RecordType == null) return;
            _log.Items.Add($"{progress.Completed} / {progress.Total}  {progress.RecordType}");
            _log.ScrollIntoView(_log.Items[^1]);
        }

        void Cancel()
        {
            if (_finished || _cancellation.IsCancellationRequested) return;
            _cancellation.Cancel();
            _cancel.IsEnabled = false;
            _message.Text = _isJapanese ? "中止しています (送った要求の応答を待っています)..." : "Canceling (waiting for the responses to the requests already sent)...";
        }

        //閉じる操作は中止として扱い、更新が止まるまで閉じない
        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_finished)
            {
                e.Cancel = true;
                Cancel();
            }
            base.OnClosing(e);
        }
    }
}
