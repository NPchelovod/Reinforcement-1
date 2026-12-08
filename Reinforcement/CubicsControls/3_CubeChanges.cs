using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RevitApprovalAudit
{
    internal sealed class CubePosition
    {
        public readonly double X;
        public readonly double Y;
        public readonly double Z;

        public CubePosition(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double DistanceTo(CubePosition other)
        {
            double dx = X - other.X;
            double dy = Y - other.Y;
            double dz = Z - other.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:0.##}; {1:0.##}; {2:0.##}", X, Y, Z);
        }
    }

    internal sealed class CubeState
    {
        public readonly long Id;
        public readonly string UniqueId;
        public readonly string Number;
        public readonly string Flags;
        public readonly long TypeId;
        public readonly long FamilyId;
        public readonly string Family;
        public readonly string Type;
        public readonly CubePosition Position;

        public CubeState(long id, string uniqueId, string number, string flags, long typeId, long familyId,
            string family, string type, CubePosition position)
        {
            Id = id;
            UniqueId = uniqueId;
            Number = number;
            Flags = flags;
            TypeId = typeId;
            FamilyId = familyId;
            Family = family;
            Type = type;
            Position = position;
        }
    }

    internal sealed class CubeChange
    {
        public readonly string Kind;
        public readonly CubeState Before;
        public readonly CubeState After;
        public readonly string Detail;

        public CubeChange(string kind, CubeState before, CubeState after, string detail = null)
        {
            Kind = kind;
            Before = before;
            After = after;
            Detail = detail;
        }

        public static void Compare(List<CubeChange> changes, CubeState before, CubeState after, bool deleted)
        {
            if (before == null && after == null) return;
            if (before == null) { changes.Add(new CubeChange("ADDED", null, after)); return; }
            if (after == null)
            {
                changes.Add(new CubeChange(deleted ? "DELETED" : "OUT_OF_SCOPE", before, null));
                return;
            }
            if (before.UniqueId != after.UniqueId)
            {
                changes.Add(new CubeChange("DELETED", before, null, "ElementId reused"));
                changes.Add(new CubeChange("ADDED", null, after, "ElementId reused"));
                return;
            }

            bool flagsChanged = before.Flags != after.Flags;
            bool typeChanged = before.TypeId != after.TypeId || before.Family != after.Family || before.Type != after.Type;
            bool numberChanged = before.Number != after.Number;
            if (flagsChanged || typeChanged || numberChanged)
            {
                string kind = flagsChanged ? "APPROVAL" : typeChanged ? "TYPE_CHANGED" : "NUMBER_CHANGED";
                var details = new List<string>();
                if (typeChanged) details.Add("type_changed");
                if (numberChanged) details.Add("cube_number_changed");
                changes.Add(new CubeChange(kind, before, after, string.Join("; ", details)));
            }
        }
    }

    internal sealed class ReplacementFinder
    {
        private static readonly TimeSpan Window = TimeSpan.FromSeconds(60);
        private const double MaxDistanceMm = 50;
        private readonly List<Pending> pending = new List<Pending>();

        private sealed class Pending
        {
            public readonly CubeState Cube;
            public readonly bool Added;
            public readonly DateTimeOffset Time;
            public readonly string Batch;

            public Pending(CubeState cube, bool added, DateTimeOffset time, string batch)
            {
                Cube = cube;
                Added = added;
                Time = time;
                Batch = batch;
            }
        }

        public void Clear()
        {
            pending.Clear();
        }

        public List<CubeChange> Observe(List<CubeChange> changes, DateTimeOffset time, string batch)
        {
            pending.RemoveAll(x => time - x.Time > Window);
            var delta = new List<Pending>();
            foreach (var change in changes)
            {
                if (change.Kind != "ADDED" && change.Kind != "DELETED") continue;
                bool added = change.Kind == "ADDED";
                var cube = added ? change.After : change.Before;
                pending.RemoveAll(x => x.Cube.UniqueId == cube.UniqueId);
                if (cube.Position != null && !string.IsNullOrEmpty(cube.Number)) delta.Add(new Pending(cube, added, time, batch));
            }
            if (delta.Count == 0) return new List<CubeChange>();
            pending.AddRange(delta);

            var result = new List<CubeChange>();
            var consumed = new HashSet<Pending>();
            foreach (var number in pending.GroupBy(x => x.Cube.Number, StringComparer.Ordinal))
            {
                var removed = number.Where(x => !x.Added).ToArray();
                var added = number.Where(x => x.Added).ToArray();
                foreach (var old in removed)
                {
                    var candidates = added.Where(x => Close(old, x)).Take(2).ToArray();
                    if (candidates.Length != 1) continue;
                    var replacement = candidates[0];
                    if (old.Batch != batch && replacement.Batch != batch) continue;
                    if (removed.Count(x => Close(x, replacement)) != 1) continue;

                    consumed.Add(old);
                    consumed.Add(replacement);
                    double distance = old.Cube.Position.DistanceTo(replacement.Cube.Position);
                    string detail = string.Format(CultureInfo.InvariantCulture,
                        "{0}; distance_mm={1:0.##}; deleted_batch={2}; added_batch={3}",
                        old.Batch == replacement.Batch ? "same_event" : "nearby_events", distance, old.Batch, replacement.Batch);
                    result.Add(new CubeChange("REPLACEMENT_CANDIDATE", old.Cube, replacement.Cube, detail));
                }
            }
            pending.RemoveAll(consumed.Contains);
            return result;
        }

        private static bool Close(Pending removed, Pending added)
        {
            return removed.Cube.UniqueId != added.Cube.UniqueId && removed.Cube.Position.DistanceTo(added.Cube.Position) <= MaxDistanceMm;
        }
    }
}
