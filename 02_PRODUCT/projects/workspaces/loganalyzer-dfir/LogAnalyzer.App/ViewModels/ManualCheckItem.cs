using CommunityToolkit.Mvvm.ComponentModel;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Flow;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>One question the controller answers by looking (seals, BIOS password, documents): Da / NU / Nu pot verifica / Nu se aplică, plus a note (the reason of the last one).</summary>
    public sealed partial class ManualCheckItem : ObservableObject
    {
        public ManualCheckItem(ManualCheck check) { Check = check; }
        public ManualCheck Check { get; }

        [ObservableProperty] private ManualAnswer _answer = ManualAnswer.NotAnswered;
        [ObservableProperty] private string _note = "";
        /// <summary>What the previous control answered, when it was „NU” or „Nu se aplică”; empty otherwise. The answer itself is given again.</summary>
        [ObservableProperty] private string _previous = "";

        public bool IsYes { get => Answer == ManualAnswer.Yes; set { if (value) Answer = ManualAnswer.Yes; } }
        public bool IsNo { get => Answer == ManualAnswer.No; set { if (value) Answer = ManualAnswer.No; } }
        public bool IsCannot { get => Answer == ManualAnswer.CannotCheck; set { if (value) Answer = ManualAnswer.CannotCheck; } }
        public bool IsNotApplicable { get => Answer == ManualAnswer.NotApplicable; set { if (value) Answer = ManualAnswer.NotApplicable; } }
        public string GroupName => "manual-" + Check.Id;

        /// <summary>The label before the box: what is written there is a remark, or the reason why the question does not apply.</summary>
        public string NoteLabel => IsNotApplicable ? "Motivul:" : "Observație:";
        /// <summary>The same, for a screen reader.</summary>
        public string NoteName => IsNotApplicable ? "Motivul pentru care această verificare nu se aplică" : "Observație la această verificare";
        /// <summary>„Nu se aplică” chosen without its reason: what is missing and what that means; empty otherwise.</summary>
        public string ReasonMissing => IsNotApplicable && string.IsNullOrWhiteSpace(Note)
            ? "Scrieți motivul: fără el, „Nu se aplică” nu se socotește, iar întrebarea rămâne neverificată în raport." : "";

        /// <summary>Who said „Nu se aplică” or last changed its reason: printed with it.</summary>
        private string? _by;

        /// <summary>The text of the other kind: the remark while „Nu se aplică” is chosen, the reason otherwise. The remark of a „NU” is never taken as the reason (R19C-4).</summary>
        private string _other = "";

        /// <summary>Back to unanswered, with nothing kept for later.</summary>
        public void Clear() { Answer = ManualAnswer.NotAnswered; Note = ""; _other = ""; }

        partial void OnAnswerChanged(ManualAnswer oldValue, ManualAnswer value)
        {
            _by = value == ManualAnswer.NotApplicable ? OperatorIdentity.WhoNamed : null;
            // what was written before any answer is the remark of none: with „Nu se aplică” as the first answer it is the reason, and stays in the box (R20B-5)
            bool reasonWrittenFirst = oldValue == ManualAnswer.NotAnswered && value == ManualAnswer.NotApplicable && !string.IsNullOrWhiteSpace(Note);
            if (!reasonWrittenFirst && oldValue == ManualAnswer.NotApplicable != (value == ManualAnswer.NotApplicable)) (Note, _other) = (_other, Note);
            OnPropertyChanged(nameof(IsYes)); OnPropertyChanged(nameof(IsNo)); OnPropertyChanged(nameof(IsCannot)); OnPropertyChanged(nameof(IsNotApplicable));
            OnPropertyChanged(nameof(NoteLabel)); OnPropertyChanged(nameof(NoteName)); OnPropertyChanged(nameof(ReasonMissing));
        }

        partial void OnNoteChanged(string? oldValue, string newValue)
        {
            if (!IsNotApplicable) return;
            _by = OperatorIdentity.WhoNamed;
            if (string.IsNullOrWhiteSpace(oldValue) == string.IsNullOrWhiteSpace(newValue)) return;
            OnPropertyChanged(nameof(ReasonMissing));
            OnPropertyChanged(nameof(Answer));   // with or without its reason the answer counts differently: whoever counts the answers does it again
        }

        /// <summary>The answer as it counts: without its reason „Nu se aplică” is no answer.</summary>
        public ManualCheckResult ToResult()
        {
            var given = new ManualCheckResult(Check.Id, Answer, Note.Trim(), _by);
            return given with { Answer = ManualChecks.Counted(given), By = ManualChecks.Counted(given) == ManualAnswer.NotApplicable ? _by : null };
        }
    }
}
