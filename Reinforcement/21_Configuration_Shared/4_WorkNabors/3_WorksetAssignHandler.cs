using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement.Worksets
{
    internal enum WorksetScope { ActiveView, Selection, EntireModel }

    internal sealed class WorksetAssignmentRequest
    {
        public WorksetAssignmentRequest(IEnumerable<WorksetRule> rules, WorksetScope scope, bool createMissing)
        {
            Rules = rules.Where(rule => rule.IsEnabled).Select(rule => rule.Copy()).ToList();
            foreach (var rule in Rules) rule.Validate();
            Scope = scope;
            CreateMissing = createMissing;
        }

        public IReadOnlyList<WorksetRule> Rules { get; }
        public WorksetScope Scope { get; }
        public bool CreateMissing { get; }
    }

    public sealed class WorksetPlanRow
    {
        public string WorksetName { get; internal set; }
        public string Status { get; internal set; }
        public int MoveCount { get; internal set; }
        public int AlreadyAssigned { get; internal set; }
        public int Blocked { get; internal set; }
    }

    internal sealed class WorksetMove
    {
        public ElementId Id { get; set; }
        public string UniqueId { get; set; }
        public WorksetId Source { get; set; }
        public string Target { get; set; }

        public bool SameAs(WorksetMove move) =>
            Id.Equals(move.Id) && UniqueId == move.UniqueId && Source.Equals(move.Source)
            && string.Equals(Target, move.Target, StringComparison.OrdinalIgnoreCase);
    }

    internal sealed class WorksetPlan
    {
        public WorksetPlan(WorksetAssignmentRequest request) => Request = request;

        public WorksetAssignmentRequest Request { get; }
        public List<WorksetPlanRow> Rows { get; } = new List<WorksetPlanRow>();
        public List<WorksetMove> Moves { get; } = new List<WorksetMove>();
        public List<string> ToCreate { get; } = new List<string>();
        public int Unmatched { get; set; }
        public bool HasChanges => Moves.Count > 0 || ToCreate.Count > 0;

        public bool SameChanges(WorksetPlan plan)
        {
            if (!ToCreate.SequenceEqual(plan.ToCreate, StringComparer.OrdinalIgnoreCase) || Moves.Count != plan.Moves.Count)
                return false;
            for (int i = 0; i < Moves.Count; i++)
                if (!Moves[i].SameAs(plan.Moves[i])) return false;
            return true;
        }
    }
}
