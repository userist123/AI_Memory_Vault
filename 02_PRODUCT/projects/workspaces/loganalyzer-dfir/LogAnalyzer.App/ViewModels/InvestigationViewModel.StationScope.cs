using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.UI.Services;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// The scope of this station in the form of an investigation (R15B F1, F2, F4): only empty fields are filled, what a person typed stays, what was copied follows the station's scope
    /// when it changes and leaves the form when the evidence is of another station.
    /// </summary>
    public partial class InvestigationViewModel
    {
        private static readonly string[] ScopeFieldNames =
        [
            "scopul", "aprobatorul", "sistemele în scop", "începutul perioadei", "sfârșitul perioadei", "motivul", "categoria sistemului", "nivelul de clasificare",
            "actul care autorizează", "observațiile", "marcajul raportului",
        ];
        private const int MarkingField = 10;

        /// <summary>What was copied from the station's scope into each field (null = not copied).</summary>
        private readonly object?[] _copied = new object?[11];
        /// <summary>The station's scope the form last took values from (or was compared with).</summary>
        private CaseScope? _copiedFrom;
        /// <summary>What the last <see cref="AskScopeAtStart"/> or check before a run has to say; null when the form was left as it was.</summary>
        private string? _stationScopeSentence;

        private object?[] FormValues() =>
            [ScopePurpose, ScopeApprover, ScopeSystems, ScopeFrom, ScopeTo, LegalBasisIndex, NetworkIndex, ClassificationIndex, ScopeAct, _scopeNotes, ScopeMarking];

        private static object?[] StationValues(CaseScope s) =>
        [
            s.Purpose, s.Approver, string.Join("; ", s.SystemsInScope), s.PeriodFromUtc?.UtcDateTime.Date, s.PeriodToUtc?.UtcDateTime.Date,
            s.LegalBasis switch { LegalBasis.Incident => 0, LegalBasis.Audit => 1, LegalBasis.Control => 2, _ => -1 },
            s.Network switch { NetworkCategory.AirGappedNetwork => 0, NetworkCategory.StandalonePc => 1, NetworkCategory.Connected => 2, _ => -1 },
            s.Classification switch { ClassificationLevel.Classified => 0, ClassificationLevel.Unclassified => 1, _ => -1 },
            s.AuthorizingAct, s.Notes, s.Marking,
        ];

        private static bool IsEmptyValue(object? v) => v is null || v is -1 || v is string t && t.Trim().Length == 0;

        private void PutValue(int i, object? v)
        {
            switch (i)
            {
                case 0: ScopePurpose = (string)v!; break;
                case 1: ScopeApprover = (string)v!; break;
                case 2: ScopeSystems = (string)v!; break;
                case 3: ScopeFrom = (DateTime?)v; break;
                case 4: ScopeTo = (DateTime?)v; break;
                case 5: LegalBasisIndex = (int)v!; break;
                case 6: NetworkIndex = (int)v!; break;
                case 7: ClassificationIndex = (int)v!; break;
                case 8: ScopeAct = (string)v!; break;
                case 9: _scopeNotes = (string)v!; break;
                default: ScopeMarking = (string)v!; break;
            }
            _copied[i] = v;
        }

        /// <summary>For a scope of this station confirmed in this session: brings the form up to date and returns what has to be said before a run, or null.</summary>
        private string? CopyStationScope()
        {
            if (LiveCase.CurrentScope is not { IsConfirmed: true } s) { ProposeScopeMarking(); return null; }
            var station = StationValues(s);
            var form = FormValues();
            bool changed = _copiedFrom is { } old && ScopeForm.Changes(old, s).Count > 0, first = _copiedFrom is null;
            // untouched: every field that says something says what was copied (or is the marking the application proposed)
            bool untouched = Enumerable.Range(0, form.Length).All(i =>
                IsEmptyValue(form[i]) || Equals(form[i], _copied[i]) || i == MarkingField && ScopeMarking == _scopeMarkingProposed);
            ProposeScopeMarking();
            if (changed && untouched)
            {
                for (int i = 0; i < MarkingField; i++) PutValue(i, station[i]);
                ScopeMarking = _scopeMarkingProposed = ReportMarking.Proposed;
                _copied[MarkingField] = ScopeMarking;
                _copiedFrom = s;
                return "Scopul stației s-a schimbat de la ultima copiere. Formularul poartă acum scopul nou din fereastra „Scopul cazului stației” (și actul, aprobatorul, marcajul). " +
                       "Nu s-a pornit nimic: verificați-l și apăsați din nou.";
            }

            var filled = new List<string>();
            if (BuildScope().MissingFields().Count > 0)
                for (int i = 0; i < MarkingField; i++)
                    if (IsEmptyValue(FormValues()[i]) && !IsEmptyValue(station[i])) { PutValue(i, station[i]); filled.Add(ScopeFieldNames[i]); }
            if (ScopeMarking.Length > 0 && ScopeMarking == _scopeMarkingProposed) _copied[MarkingField] = ScopeMarking;
            var added = filled.Count == 0 ? "" : "Am completat din scopul stației (fereastra „Scopul cazului stației”) numai câmpurile goale: " + string.Join(", ", filled) + ". ";
            if (filled.Count > 0 || changed || first) _copiedFrom = s;
            var differences = changed || first ? ScopeForm.Changes(BuildScope(), s) : [];
            if (differences.Count > 0)
                return $"Scopul stației este altul decât cel din formular ({(changed ? "a fost schimbat după ce l-am copiat aici" : "formularul a fost scris separat")}). Am păstrat ce ați scris dumneavoastră. " + added +
                       "Diferă (formular → stație): " + string.Join("; ", differences) + ". Nu s-a pornit nimic: verificați și apăsați din nou.";
            return filled.Count == 0 ? null : added + "Ce ați scris dumneavoastră a rămas. Nu s-a pornit nimic: verificați și apăsați din nou.";
        }

        /// <summary>
        /// Before a run on this station: true when the form was changed here, so it is shown and the run waits for a second press. The window of the scope opens only for an incomplete form.
        /// </summary>
        private bool StationScopeNeedsASecondLook()
        {
            _stationScopeSentence = null;
            if (!CollectFromThisStation) return false;
            if (BuildScope().MissingFields().Count > 0)
            {
                // a form nobody wrote in, filled from the window the person has just confirmed by this same press: there is nothing to tell apart, the run goes on
                bool onlyTheWindow = !LiveCase.ScopeConfirmedThisSession && FormValues().Take(MarkingField).All(IsEmptyValue);
                AskScopeAtStart();
                if (onlyTheWindow && BuildScope().MissingFields().Count == 0) _stationScopeSentence = null;
            }
            else if (LiveCase.ScopeConfirmedThisSession) _stationScopeSentence = CopyStationScope();
            return _stationScopeSentence is not null;
        }

        /// <summary>The evidence is of another station: what was copied from this station's scope and not changed since leaves the form.</summary>
        private void TakeBackStationScope()
        {
            var form = FormValues();
            for (int i = 0; i < _copied.Length; i++)
            {
                if (_copied[i] is null || !Equals(form[i], _copied[i])) continue;
                PutValue(i, form[i] switch { string => "", int => -1, _ => null });
                if (i == MarkingField) _scopeMarkingProposed = "";
            }
            Array.Clear(_copied);
            _copiedFrom = null;
            _stationScopeSentence = null;
        }
    }
}
