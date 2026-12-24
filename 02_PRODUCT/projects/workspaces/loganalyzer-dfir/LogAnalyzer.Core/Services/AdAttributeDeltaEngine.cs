using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services
{
    public class AdAttributeDeltaEngine
    {
        public List<AdAttributeDelta> ExtractDeltas(IEnumerable<ParsedEvent> events)
        {
            var deltas = new List<AdAttributeDelta>();
            if (events == null) return deltas;

            var list = events.ToList();

            // 1. Modificare Obiect Serviciu Director (EID 5136)
            foreach (var e in list.Where(e => e.EventId == 5136))
            {
                string attrName = EventFields.Get(e, "AttributeLDAPDisplayName", "Attribute LDAP Display Name", "LDAP Display Name", "AttributeName");
                string attrVal = EventFields.Get(e, "AttributeValue", "Attribute Value", "Value");
                string op = EventFields.Get(e, "OperationType", "Operation Type", "Type");
                if (op == "%%14674") op = "Value Added";
                if (op == "%%14675") op = "Value Deleted";
                string dn = EventFields.Get(e, "ObjectDN", "Object DN", "DN", "ObjectName");
                string cls = EventFields.Get(e, "ObjectClass", "Class", "Object Class");
                bool added = op.Contains("Add", StringComparison.OrdinalIgnoreCase);
                bool deleted = op.Contains("Delete", StringComparison.OrdinalIgnoreCase);

                string impact = "De verificat";
                if (attrName.Contains("servicePrincipalName", StringComparison.OrdinalIgnoreCase)) impact = "Ridicat (atribut folosit la Kerberoasting)";
                if (attrName.Contains("userAccountControl", StringComparison.OrdinalIgnoreCase)) impact = "Ridicat (setări de autentificare ale contului)";
                if (attrName.Contains("adminCount", StringComparison.OrdinalIgnoreCase)) impact = "Ridicat (cont protejat AdminSDHolder)";
                if (attrName.Contains("msDS-AllowedToDelegateTo", StringComparison.OrdinalIgnoreCase)) impact = "Ridicat (delegare constrânsă)";

                deltas.Add(new AdAttributeDelta
                {
                    ObjectClass = cls,
                    ObjectDn = dn,
                    AttributeName = attrName,
                    // an event 5136 carries one value: it is the old one for a removal, the new one for an addition
                    OldValue = deleted ? attrVal : EventFields.Unknown,
                    NewValue = deleted ? "(eliminată)" : attrVal,
                    Operation = added ? "Valoare adăugată" : deleted ? "Valoare ștearsă" : op,
                    ModifiedBy = EventFields.Get(e, "SubjectUserName", "Account Name"),
                    SecurityImpact = impact,
                    Timestamp = e.TimeCreated
                });
            }

            // 2. Modificare Cont Utilizator (EID 4738)
            foreach (var e in list.Where(e => e.EventId == 4738))
            {
                string msg = e.Message ?? string.Empty;
                string target = EventFields.Get(e, "TargetUserName", "Target Account Name");
                string caller = EventFields.Get(e, "SubjectUserName", "Subject: Account Name", "Account Name");

                bool preauthOff = msg.Contains("DONT_REQ_PREAUTH", StringComparison.OrdinalIgnoreCase)
                    || (msg.Contains("Don't Require Preauth", StringComparison.OrdinalIgnoreCase) && !msg.Contains("Don't Require Preauth' - Disabled", StringComparison.OrdinalIgnoreCase));
                if (preauthOff)
                {
                    deltas.Add(new AdAttributeDelta
                    {
                        ObjectClass = "user",
                        ObjectDn = target,
                        AttributeName = "userAccountControl: DONT_REQ_PREAUTH",
                        OldValue = EventFields.Unknown,
                        NewValue = "activat",
                        Operation = "Opțiune activată",
                        ModifiedBy = caller,
                        SecurityImpact = "Ridicat (contul nu mai cere pre-autentificare Kerberos)",
                        Timestamp = e.TimeCreated
                    });
                }

                if (EventFields.Find(e, "ServicePrincipalNames", "Service Principal Names") is { } spn)
                {
                    deltas.Add(new AdAttributeDelta
                    {
                        ObjectClass = "user",
                        ObjectDn = target,
                        AttributeName = "servicePrincipalName",
                        OldValue = EventFields.Unknown,
                        NewValue = spn,
                        Operation = "Valoare prezentă în eveniment",
                        ModifiedBy = caller,
                        SecurityImpact = "Ridicat (atribut folosit la Kerberoasting)",
                        Timestamp = e.TimeCreated
                    });
                }
            }

            return deltas;
        }
    }
}
