using System.Collections.Generic;

namespace LogAnalyzer.UI.ViewModels
{
    public partial class StationControlViewModel
    {
        /// <summary>The registers of the page that were opened (one never opened holds nothing typed, and is not created to be asked).</summary>
        internal IEnumerable<IUnsavedEdits> OpenedRegisters
        {
            get
            {
                if (_updateRegister is not null) yield return _updateRegister;
                if (_interventionRegister is not null) yield return _interventionRegister;
                if (_backupRegister is not null) yield return _backupRegister;
            }
        }
    }
}
