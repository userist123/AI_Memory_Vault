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

        /// <summary>The date of the accreditation as it was typed beside „Da” (<see cref="AccreditationDate"/>); empty = none is given, and nothing more is said.</summary>
        [ObservableProperty] private string _validUntil = "";
        /// <summary>The day of the control the date is judged on; null = before a control, today.</summary>
        [ObservableProperty] private DateOnly? _controlDay;

        /// <summary>The second box is on the page: only for the accreditation, and only beside the „Da” it belongs to.</summary>
        public bool AsksDate => Check.Id == AccreditationDate.CheckId && IsYes;

        /// <summary>What the typed date means, or why it is refused; empty without a date.</summary>
        public string ValidUntilNote => !AsksDate ? ""
            : !AccreditationDate.TryRead(ValidUntil, out var until, out var problem) ? problem + " Cât timp data nu este înțeleasă, răspunsul nu se socotește, iar întrebarea rămâne neverificată în raport. Corectați data sau ștergeți-o."
            : until is not { } date ? ""
            : AccreditationDate.Sentence(date, Day) + "." + (date < Day ? " Se socotește ca o abatere, la fel ca un răspuns „NU”, și cere o măsură." : "");

        /// <summary>The note asks for something: a date that is refused, that had passed, or that is near.</summary>
        public bool ValidUntilNeedsCare => AsksDate && (!AccreditationDate.TryRead(ValidUntil, out var until, out _) || until is { } date && date.DayNumber - Day.DayNumber < AccreditationDate.RenewWithinDays);

        private DateOnly Day => ControlDay ?? AccreditationDate.DayOf(DateTimeOffset.UtcNow);

        partial void OnControlDayChanged(DateOnly? value) { OnPropertyChanged(nameof(ValidUntilNote)); OnPropertyChanged(nameof(ValidUntilNeedsCare)); }

        partial void OnValidUntilChanged(string? oldValue, string newValue)
        {
            OnPropertyChanged(nameof(ValidUntilNote)); OnPropertyChanged(nameof(ValidUntilNeedsCare));
            if (!AsksDate) return;
            var before = (AccreditationDate.TryRead(oldValue, out var was, out _), was);
            if (before != (AccreditationDate.TryRead(newValue, out var now, out _), now)) OnPropertyChanged(nameof(Answer));   // with another date the answer can count differently
        }

        /// <summary>Back to unanswered, with nothing kept for later.</summary>
        public void Clear() { Answer = ManualAnswer.NotAnswered; Note = ""; _other = ""; ValidUntil = ""; }

        partial void OnAnswerChanged(ManualAnswer oldValue, ManualAnswer value)
        {
            _by = value == ManualAnswer.NotApplicable ? OperatorIdentity.WhoNamed : null;
            // what was written before any answer is the remark of none: with „Nu se aplică” as the first answer it is the reason, and stays in the box (R20B-5)
            bool reasonWrittenFirst = oldValue == ManualAnswer.NotAnswered && value == ManualAnswer.NotApplicable && !string.IsNullOrWhiteSpace(Note);
            if (!reasonWrittenFirst && oldValue == ManualAnswer.NotApplicable != (value == ManualAnswer.NotApplicable)) (Note, _other) = (_other, Note);
            OnPropertyChanged(nameof(IsYes)); OnPropertyChanged(nameof(IsNo)); OnPropertyChanged(nameof(IsCannot)); OnPropertyChanged(nameof(IsNotApplicable));
            OnPropertyChanged(nameof(NoteLabel)); OnPropertyChanged(nameof(NoteName)); OnPropertyChanged(nameof(ReasonMissing));
            OnPropertyChanged(nameof(AsksDate)); OnPropertyChanged(nameof(ValidUntilNote)); OnPropertyChanged(nameof(ValidUntilNeedsCare));
        }

        partial void OnNoteChanged(string? oldValue, string newValue)
        {
            if (!IsNotApplicable) return;
            _by = OperatorIdentity.WhoNamed;
            if (string.IsNullOrWhiteSpace(oldValue) == string.IsNullOrWhiteSpace(newValue)) return;
            OnPropertyChanged(nameof(ReasonMissing));
            OnPropertyChanged(nameof(Answer));   // with or without its reason the answer counts differently: whoever counts the answers does it again
        }

        /// <summary>The answer as it counts: without its reason „Nu se aplică” is no answer, and neither is a „Da” beside a date that cannot be read.</summary>
        public ManualCheckResult ToResult()
        {
            var given = new ManualCheckResult(Check.Id, Answer, Note.Trim(), _by);
            if (AsksDate) given = AccreditationDate.TryRead(ValidUntil, out var until, out _) ? given with { ValidUntil = until } : given with { Answer = ManualAnswer.NotAnswered };
            return given with { Answer = ManualChecks.Counted(given), By = ManualChecks.Counted(given) == ManualAnswer.NotApplicable ? _by : null };
        }
    }
}
