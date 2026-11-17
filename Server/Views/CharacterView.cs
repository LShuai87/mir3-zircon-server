using DevExpress.XtraEditors;
using Server.Envir;

namespace Server.Views
{
    public partial class CharacterView : XtraForm
    {
        public CharacterView()
        {
            InitializeComponent();

            CharacterGridControl.DataSource = SEnvir.CharacterInfoList?.Binding;
            AccountLookUpEdit.DataSource = SEnvir.AccountInfoList?.Binding;

            CharacterGridView.ShowingEditor += (sender, args) =>
            {
                var character = CharacterGridView.GetFocusedRow() as Server.DBModels.CharacterInfo;
                if (character?.Account?.ControlMode == Server.DBModels.AccountControlMode.SystemBot) args.Cancel = true;
            };
            CharacterGridView.OptionsSelection.MultiSelect = true;
            CharacterGridView.OptionsSelection.MultiSelectMode = DevExpress.XtraGrid.Views.Grid.GridMultiSelectMode.CellSelect;
        }
    }
}