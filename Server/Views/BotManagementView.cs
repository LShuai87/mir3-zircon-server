using System;
using System.Linq;
using System.Windows.Forms;
using BotContracts;
using DevExpress.XtraEditors;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Views.Grid;
using Server.Bots;

namespace Server.Views
{
    // Local controls never edit DBObjects or identity/permission fields through a property grid.
    internal sealed class BotManagementView : XtraForm
    {
        readonly GridControl grid = new GridControl { Dock = DockStyle.Fill };
        readonly GridView view = new GridView();
        readonly Label status = new Label { Dock = DockStyle.Top, Height = 64 };
        readonly Timer timer = new Timer { Interval = 500 };
        Response snapshot;
        internal BotManagementView()
        {
            Text = "Bot 服务与角色管理"; Width = 1100; Height = 600;
            grid.MainView = view; view.OptionsBehavior.Editable = false;
            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36 };
            foreach (var action in new[] { "Pause", "Resume", "Revoke", "Enable", "Emergency" })
            {
                var operation = action;
                var button = new SimpleButton { Text = action, Width = 110 };
                button.Click += (sender, args) =>
                {
                    var selected = view.GetFocusedRow() as BotBindingView;
                    if (selected == null || snapshot == null) return;
                    status.Text = BotHost.PostLocal(operation, selected.CharacterId, snapshot.ServerRunId) ?
                        "已提交；等待游戏线程执行，状态刷新后确认结果。" : "本地队列已满。";
                };
                toolbar.Controls.Add(button);
            }
            Controls.Add(grid); Controls.Add(toolbar); Controls.Add(status);
            timer.Tick += (sender, args) => RefreshSnapshot(); timer.Start(); RefreshSnapshot();
            FormClosed += (sender, args) => timer.Dispose();
        }
        void RefreshSnapshot()
        {
            var json = BotHost.SnapshotJson;
            if (json == null) { status.Text = "Bot 控制口未运行或已停止。"; grid.DataSource = null; return; }
            var selected = (view.GetFocusedRow() as BotBindingView)?.BindingId;
            snapshot = BotHost.SnapshotCodec().Deserialize<Response>(json);
            status.Text = snapshot.GatewayState + " / " + snapshot.ServiceState + " session=" + snapshot.ServiceSessionId +
                " deadline=" + snapshot.ServiceDeadlineMs + " serverTime=" + snapshot.ServerTimeMs + Environment.NewLine +
                "真人=" + snapshot.Population?.HumanPlayers + " 假人=" + snapshot.Population?.BotPlayers +
                " 观察连接=" + snapshot.Population?.Observers + "; " + snapshot.Message;
            grid.DataSource = snapshot.Bindings;
            if (selected.HasValue) for (int row = 0; row < view.RowCount; row++)
                if ((view.GetRow(row) as BotBindingView)?.BindingId == selected) { view.FocusedRowHandle = row; break; }
        }
    }
}
