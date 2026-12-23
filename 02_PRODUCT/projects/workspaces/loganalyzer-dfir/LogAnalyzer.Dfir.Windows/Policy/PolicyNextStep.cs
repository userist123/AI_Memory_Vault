using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Policy;

namespace LogAnalyzer.Dfir.Windows.Policy;

public enum PolicyStepKind { Open, Register, Validate, DryRun, Approve, WaitForApprover, ComputePlan, Apply, Assess, Nothing }

/// <summary>
/// The one thing to do next on the policy screen, in words, so the operator does not have to know the lifecycle (owner 2026-10-11: „să spună
/// omului: ca să faci aia trebuie să faci aia"). <see cref="Button"/> is empty when the operator cannot do the step from this account.
/// </summary>
public sealed record PolicyNextStep(PolicyStepKind Kind, string Text, string Button)
{
    public bool CanAct => Button.Length > 0;

    public static PolicyNextStep For(bool policyOpen, PolicyRecord? record, string currentOperator, bool approvalReasonGiven, bool planComputed, int planToChange, bool canApply,
                                     string? applyRefusal = null, int unreadable = 0, int total = 0)
    {
        if (!policyOpen)
            return new(PolicyStepKind.Open, "Pasul 1: deschideți politica. Alegeți fișierul primit (de exemplu un backup GPO arhivat .zip) sau folderul backup-ului GPO.", "Deschide politica…");
        if (record is null)
            return new(PolicyStepKind.Register, "Pasul următor: înregistrați politica în biblioteca aplicației. Se păstrează amprenta ei (SHA-256), ca nimeni să nu o poată schimba pe ascuns.", "Înregistrează politica");
        switch (record.Status)
        {
            case PolicyStatus.Draft:
                return new(PolicyStepKind.Validate, "Pasul următor: validați politica. Aplicația verifică dacă fiecare regulă este completă și poate fi citită.", "Validează");
            case PolicyStatus.Validated:
                // A read that could not read every setting leaves the policy validated: saying only „rulare de probă” again sends the person in a circle.
                if (planComputed && unreadable > 0)
                    return new(PolicyStepKind.DryRun,
                        $"La ultima citire a stației: {total - unreadable} din {RoText.Count(total, "setare citită", "setări citite")}; " +
                        $"{RoText.Count(unreadable, "setare nu a putut fi citită", "setări nu au putut fi citite")}, deci politica rămâne „Validată” și nu poate fi aprobată. " +
                        "Motivul fiecăreia este în tabelul „Plan”, coloana „Motiv / impact”. Dacă este lipsă de drepturi, porniți aplicația ca administrator Windows („Executare ca administrator”), deschideți aceeași politică și rulați din nou proba.",
                        "Rulare de probă");
                return new(PolicyStepKind.DryRun, "Pasul următor: rulare de probă. Aplicația citește fiecare setare de pe stație, fără să schimbe nimic.", "Rulare de probă");
            case PolicyStatus.Tested:
                if (Same(currentOperator, record.RegisteredBy) || Same(currentOperator, record.Author))
                    return new(PolicyStepKind.WaitForApprover,
                        $"Pasul următor: aprobarea. O face alt administrator al aplicației decât {record.RegisteredBy}, care a înregistrat politica (nimeni nu-și aprobă propria politică), în același cont Windows. " +
                        "Apăsați „Încheie sesiunea și închide aplicația” (pagina „Autentificare și conturi”). El pornește aplicația, se autentifică (un cont creat în aplicație intră numai cu card), " +
                        "deschide aceeași politică, scrie „Justificare aprobare” și apasă „Aprobă”. Cine aprobă nu mai poate aplica planul: aplicarea o face alt administrator.", "");
                if (!planComputed)
                    return new(PolicyStepKind.ComputePlan, "Pasul următor: vedeți ce aprobați. Calculați planul: fiecare setare, valoarea de acum a stației și valoarea cerută. Aprobarea se poate face numai după aceea.", "Calculează planul");
                return approvalReasonGiven
                    ? new(PolicyStepKind.Approve, "Pasul următor: citiți setările din tabelul „Plan”, apoi aprobați politica. Justificarea scrisă se păstrează în istoric. Cine aprobă nu mai poate aplica planul: aplicarea o face alt administrator.", "Aprobă")
                    : new(PolicyStepKind.Approve, "Pasul următor: citiți setările din tabelul „Plan” (clic pe un rând: ce face și ce ar putea să nu mai meargă), scrieți în câmpul „Justificare aprobare” de ce aprobați politica (de exemplu numărul documentului care o cere), apoi apăsați „Aprobă”. Cine aprobă nu mai poate aplica planul: aplicarea o face alt administrator.", "");
            case PolicyStatus.RolledBack:
            case PolicyStatus.PartlyRolledBack:
                var undone = record.Status == PolicyStatus.RolledBack
                    ? "Aplicarea acestei politici a fost anulată pe această stație. "
                    : "Aplicarea a fost anulată numai în parte: unele setări au rămas schimbate (vedeți istoricul politicii sau calculați planul). ";
                var again = For(policyOpen, new PolicyRecord { Id = record.Id, Version = record.Version, Sha256 = record.Sha256, Author = record.Author, RegisteredBy = record.RegisteredBy, Status = PolicyStatus.Approved },
                    currentOperator, approvalReasonGiven, planComputed, planToChange, canApply, applyRefusal, unreadable, total);
                return again with { Text = undone + again.Text };
            case PolicyStatus.Approved:
                if (!planComputed)
                    return new(PolicyStepKind.ComputePlan, "Pasul următor: calculați planul. Vedeți exact ce setări s-ar schimba pe stație, înainte de orice modificare." +
                        (canApply && applyRefusal is not null ? " Atenție, la aplicare: " + applyRefusal : ""), "Calculează planul");
                if (planToChange == 0)
                    return new(PolicyStepKind.Assess, "Stația respectă deja politica: nu este nimic de schimbat. Puteți face raportul de conformitate.", "Verifică conformitatea");
                if (canApply && applyRefusal is not null)
                    return new(PolicyStepKind.Nothing, $"Planul are {RoText.Count(planToChange, "setare de modificat", "setări de modificat")}, dar nu îl puteți aplica acum. {applyRefusal}", "");
                return canApply
                    ? new(PolicyStepKind.Apply, $"Pasul următor: aplicați planul ({RoText.Count(planToChange, "setare", "setări")}). Vi se va cere confirmarea; fiecare setare se recitește după scriere.", "Aplică planul…")
                    : new(PolicyStepKind.Assess, "Această ediție nu modifică stația. Puteți doar verifica conformitatea față de politică.", "Verifică conformitatea");
            case PolicyStatus.Deployed:
            case PolicyStatus.Verified:
                return new(PolicyStepKind.Assess, "Politica a fost aplicată. Verificați periodic conformitatea stației față de ea.", "Verifică conformitatea");
            default:
                return new(PolicyStepKind.Open, "Politica este retrasă; nu se mai folosește. Deschideți versiunea nouă.", "Deschide politica…");
        }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
