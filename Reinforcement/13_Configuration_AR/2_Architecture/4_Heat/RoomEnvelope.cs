using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Reinforcement.Heat
{
    // Snapshot in SI units. No handles, document references or Revit dependencies.
    public enum AdjacentSpace { Heated, Outside, Custom }
    public enum SurfaceKind { Wall, Glazing, Door, Floor, Ceiling }

    public class RoomPiece
    {
        public string Label, Source;
        public SurfaceKind Kind;
        public double Area, U;

        internal double Coefficient(Section wall, Section slab, Glazing glass)
        {
            if (U > 0) return U;
            switch (Kind)
            {
                case SurfaceKind.Floor:
                case SurfaceKind.Ceiling: return slab.U;
                case SurfaceKind.Glazing: return glass.Uw;
                case SurfaceKind.Door: return 2;
                default: return wall.U;
            }
        }
    }

    public sealed class RoomFace : RoomPiece
    {
        public AdjacentSpace Exposure;
        public double Temperature = 5;
        public List<RoomPiece> Openings = new List<RoomPiece>();
        internal double OtherSide(HeatProject p) => Exposure == AdjacentSpace.Outside ? p.Outside :
            Exposure == AdjacentSpace.Heated ? p.Inside : Temperature;
    }

    public sealed class RoomEnvelope
    {
        public string Name, Notes;
        public double Length, Width, Area, Volume, Perimeter;
        public List<RoomFace> Faces = new List<RoomFace>();

        internal void Validate()
        {
            if (!(Area > 0 && Area <= 1e6 && Volume > 0 && Volume <= 1e8) ||
                Faces == null || Faces.Count == 0 || Faces.Count > 500 ||
                Faces.Any(f => f == null || f.Openings == null || !(f.Temperature >= -80 && f.Temperature <= 65)) ||
                Faces.Sum(f => f.Openings.Count) > 1000 ||
                Faces.Cast<RoomPiece>().Concat(Faces.SelectMany(f => f.Openings))
                    .Any(x => x == null || !(x.Area >= 0 && x.Area <= 1e6 && x.U >= 0 && x.U <= 100)))
                throw new InvalidDataException("Проверьте геометрию помещения, площади и коэффициенты U.");
        }

        internal void Accumulate(HeatProject p, Balance b, Section wall, Section slab, Glazing glass)
        {
            b.Area = Area;
            b.Volume = Volume;
            foreach (var face in Faces)
            {
                double net = face.Area - face.Openings.Sum(x => x.Area);
                if (net < -1e-6)
                    throw new ArgumentException("Площадь проёмов больше площади ограждения «" + face.Label + "». Проверьте размеры.");
                double t = face.OtherSide(p);
                Add(b, face, Math.Max(0, net), face.Coefficient(wall, slab, glass), t, p.Inside, face.Exposure);
                foreach (var opening in face.Openings)
                    Add(b, opening, opening.Area, opening.Coefficient(wall, slab, glass), t, p.Inside, face.Exposure);
            }
        }

        private static void Add(Balance b, RoomPiece part, double area, double u, double other,
            double inside, AdjacentSpace exposure)
        {
            double loss = area * u * (inside - other);
            b.Parts.Add(new PartLoss { Piece = part, NetArea = area, U = u, Temperature = other, Watts = loss,
                Kind = part.Kind, Heated = exposure == AdjacentSpace.Heated });
            if (exposure == AdjacentSpace.Heated) return;
            switch (part.Kind)
            {
                case SurfaceKind.Wall: b.NetWall += area; b.Wall += loss; break;
                case SurfaceKind.Glazing: b.WindowArea += area; b.Windows += loss; break;
                case SurfaceKind.Door: b.Doors += loss; b.DoorArea += area; break;
                case SurfaceKind.Floor: b.Floor += loss; b.Slab += loss; break;
                case SurfaceKind.Ceiling: b.Ceiling += loss; b.Slab += loss; break;
            }
        }
    }

    internal sealed class PartLoss
    {
        internal SurfaceKind Kind;
        internal bool Heated;
        internal RoomPiece Piece;
        internal double NetArea, U, Temperature, Watts;
    }
}
