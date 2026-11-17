using DevExpress.XtraGrid.Views.Grid;
using Server.Envir;

namespace Server.Views
{
    public partial class AccountView : DevExpress.XtraEditors.XtraForm
    {
        public AccountView()
        {
            InitializeComponent();

            var bots = new DevExpress.XtraEditors.SimpleButton { Text = "Bot 服务与角色管理", Dock = System.Windows.Forms.DockStyle.Top, Height = 30 };
            bots.Click += (sender, args) => new BotManagementView().Show(this);
            Controls.Add(bots); bots.BringToFront();

            AccountGridControl.DataSource = SEnvir.AccountInfoList?.Binding;
            AccountLookUpEdit.DataSource = SEnvir.AccountInfoList?.Binding;

            AccountGridView.ShowingEditor += (sender, args) =>
            {
                var account = AccountGridView.GetFocusedRow() as Server.DBModels.AccountInfo;
                if (account != null && account.ControlMode != Server.DBModels.AccountControlMode.Human) args.Cancel = true;
            };
            AccountGridView.OptionsSelection.MultiSelect = true;
            AccountGridView.OptionsSelection.MultiSelectMode = GridMultiSelectMode.CellSelect;
        }
    }
}