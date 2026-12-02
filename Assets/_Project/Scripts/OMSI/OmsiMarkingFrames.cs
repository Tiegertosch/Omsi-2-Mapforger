using System;
using System.Collections.Generic;
using System.Globalization;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// What road markings need from the object they are built into: the anchors of its arms, the way a line takes between
    /// two anchors, the surface the markings lie on and the lanes of its arms. <see cref="OmsiJunctionMarkings"/> works
    /// through it, so one marking system serves every object that gives one (ADR 044).
    /// </summary>
    public interface IOmsiMarkingFrame
    {
        int ArmCount { get; }

        /// <summary>The anchors of the arms, in the order of the arms, without crossings of lines.</summary>
        IReadOnlyList<OmsiMarkingAnchor> ArmAnchors { get; }

        /// <summary>
        /// Where a free marking point lies in the object frame (<see cref="OmsiMarkingPoint"/>): <paramref name="along"/>
        /// metres out along an arm from where the arm meets the object, negative inside it, and <paramref name="across"/>
        /// metres right of the arm's axis as seen leaving the object; with the direction into the object there, as
        /// <see cref="OmsiMarkingAnchor.InwardDegrees"/>. False for an arm the frame does not have or cannot place on.
        /// </summary>
        bool Place(int arm, double along, double across, out double x, out double y, out double inwardDegrees);

        /// <summary>
        /// The places across an arm a free point snaps to, left to right: its carriageway edges, lane boundaries, median
        /// edges and, where the frame knows them, the middles of the profile's lines. <see cref="OmsiMarkingPlace.Index"/> is
        /// the place's index in the arm's rows of anchors; a point keeps its place by kind, side and order instead
        /// (<see cref="OmsiMarkingPlace.KeyOf"/>, <see cref="OmsiMarkingPoint.SnapPlace"/>). Empty for an arm the frame does
        /// not have.
        /// </summary>
        IReadOnlyList<OmsiMarkingPlace> Places(int arm);

        /// <summary>
        /// The arm a point of the object frame lies on and where on it, as <see cref="Place"/> takes it; the inverse of
        /// <see cref="Place"/>. False where the frame has no arm to put the point on.
        /// </summary>
        bool Locate(double x, double y, out int arm, out double along, out double across);

        /// <summary>
        /// Where a point of the object frame lies in the frame of one given arm, as <see cref="Place"/> takes it, wherever
        /// the point is. False for an arm the frame does not have or cannot place on.
        /// </summary>
        bool LocateOn(int arm, double x, double y, out double along, out double across);

        /// <summary>
        /// The centre line of a marking between two anchors as points (x, y, height) in the object frame, or null for the
        /// usual way: a curve between two arms, straight on one arm or from a crossing.
        /// </summary>
        /// <remarks>
        /// A route has at least two points, its first at <paramref name="from"/> and its last at <paramref name="to"/>
        /// (x and y within 1e-6 m); the markings throw an <see cref="InvalidOperationException"/> otherwise. They copy the
        /// list and its points before they set heights on them, so a frame may hand out the same cached route every time.
        /// </remarks>
        List<double[]> Route(OmsiMarkingAnchor from, OmsiMarkingAnchor to);

        /// <summary>
        /// The height of the carriageway surface the markings lie on at a point of the object frame, without kerbs and
        /// pavements; or null to keep the heights of the anchors.
        /// </summary>
        /// <remarks>
        /// The markings also ask a little beyond the carriageway's edge, at the outer edges of strips along it (about half
        /// a strip's width). There a frame continues the carriageway surface instead of giving the kerb or the pavement,
        /// or edge lines would tilt up onto the kerb.
        /// </remarks>
        double? SurfaceHeight(double x, double y);

        /// <summary>
        /// True when the lane between two neighbouring anchors of an arm runs into the object, as its profile says; true too
        /// where it says nothing.
        /// </summary>
        bool RunsIn(OmsiMarkingAnchor from, OmsiMarkingAnchor to);

        /// <summary>How far beyond an arm's mouth direction arrows may lie, in metres.</summary>
        double ArrowReach(int arm);
    }

    /// <summary>A place across an arm a free marking point can snap to (<see cref="IOmsiMarkingFrame.Places"/>).</summary>
    public sealed class OmsiMarkingPlace
    {
        /// <summary>Metres right of the arm's axis, as seen leaving the object.</summary>
        public double Lateral;

        /// <summary>"edge", "lane", "median" or "line".</summary>
        public string Kind;

        /// <summary>Its index in the arm's rows of anchors.</summary>
        public int Index;

        private static readonly string[] SnapKinds = { "edge", "lane", "median", "line" };

        /// <summary>A place no further than this from the arm's axis lies on it (side <c>C</c>), in metres.</summary>
        public const double OnAxis = 0.001;

        /// <summary>
        /// The key a point keeps the place at <paramref name="index"/> of an arm's places under
        /// (<see cref="OmsiMarkingPoint.SnapPlace"/>): its kind, <c>L</c> or <c>R</c> for its side of the arm's axis (right
        /// as seen leaving the object) or <c>C</c> for a place on the axis (within <see cref="OnAxis"/>), and its order among
        /// the places of that kind on that side, counted from the outer carriageway edge inwards from 0, such as
        /// <c>edgeR0</c>, <c>laneL1</c> or <c>laneC0</c>; on the axis from left to right. So a point on the right edge stays
        /// on it when lanes come or go, and one on the centre line stays on the centre line. Null for an index outside the
        /// list or a place of another kind.
        /// </summary>
        public static string KeyOf(IReadOnlyList<OmsiMarkingPlace> places, int index)
        {
            if (places == null || index < 0 || index >= places.Count || places[index] == null || Array.IndexOf(SnapKinds, places[index].Kind) < 0)
                return null;
            var place = places[index];
            return place.Kind + SideOf(place.Lateral) + OrderOf(places, place).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// True for a key as <see cref="KeyOf"/> makes it: one of the kinds "edge", "lane", "median", "line", then <c>L</c>,
        /// <c>R</c> or <c>C</c>, then the order in digits without leading zeros.
        /// </summary>
        public static bool IsKey(string key)
        {
            return Parse(key, out _, out _, out _);
        }

        /// <summary>
        /// Where across an arm a point kept under a place key lies: on the place of that kind, side and order; where the arm
        /// has no such place any more, on the place of that kind and side nearest <paramref name="across"/>; where it has
        /// none of that kind on that side, or the key does not read, at <paramref name="across"/>.
        /// </summary>
        public static double LateralOf(IReadOnlyList<OmsiMarkingPlace> places, string key, double across)
        {
            if (places == null || !Parse(key, out var kind, out var side, out var order))
                return across;
            OmsiMarkingPlace nearest = null;
            foreach (var place in places)
            {
                if (place == null || place.Kind != kind || SideOf(place.Lateral) != side)
                    continue;
                if (OrderOf(places, place) == order)
                    return place.Lateral;
                if (nearest == null || Math.Abs(place.Lateral - across) < Math.Abs(nearest.Lateral - across))
                    nearest = place;
            }
            return nearest?.Lateral ?? across;
        }

        private static char SideOf(double lateral)
        {
            return Math.Abs(lateral) <= OnAxis ? 'C' : lateral > 0.0 ? 'R' : 'L';
        }

        /// <summary>
        /// How many places of the same kind lie on the same side further out than a place; on the axis, how many of the same
        /// kind lie on it further left.
        /// </summary>
        private static int OrderOf(IReadOnlyList<OmsiMarkingPlace> places, OmsiMarkingPlace place)
        {
            var side = SideOf(place.Lateral);
            var order = 0;
            foreach (var other in places)
                if (other != null && !ReferenceEquals(other, place) && other.Kind == place.Kind && SideOf(other.Lateral) == side &&
                    (side == 'R' ? other.Lateral > place.Lateral : other.Lateral < place.Lateral))
                    order++;
            return order;
        }

        private static bool Parse(string key, out string kind, out char side, out int order)
        {
            kind = null;
            side = '\0';
            order = 0;
            if (key == null)
                return false;
            foreach (var candidate in SnapKinds)
            {
                if (!key.StartsWith(candidate, StringComparison.Ordinal) || key.Length < candidate.Length + 2)
                    continue;
                var letter = key[candidate.Length];
                var digits = key.Substring(candidate.Length + 1);
                if (letter != 'L' && letter != 'R' && letter != 'C' || digits.Length > 1 && digits[0] == '0' ||
                    !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out order))
                    return false;
                kind = candidate;
                side = letter;
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// The marking frame of a junction the editor makes: anchors on the straight arms of its layout, curves between arms,
    /// all of it flat at the carriageway heights of the arms' profiles.
    /// </summary>
    /// <remarks>
    /// The frame takes the anchors and the number of arms from its layout once, at the first time either is asked for, and
    /// keeps them. A changed layout needs a new frame; the generator makes one for each build.
    /// </remarks>
    public sealed class OmsiJunctionMarkingFrame : IOmsiMarkingFrame
    {
        private IReadOnlyList<OmsiMarkingAnchor> armAnchors;
        private List<KeyValuePair<double, string>>[] armPlaces;
        private int armCount;

        public OmsiJunctionMarkingFrame(OmsiJunctionLayout layout)
        {
            Layout = layout ?? throw new ArgumentNullException(nameof(layout));
        }

        public OmsiJunctionLayout Layout { get; }

        public int ArmCount
        {
            get
            {
                TakeAnchors();
                return armCount;
            }
        }

        public IReadOnlyList<OmsiMarkingAnchor> ArmAnchors
        {
            get
            {
                TakeAnchors();
                return armAnchors;
            }
        }

        /// <summary>Takes the anchors, the places across the arms and the number of arms from the layout together, once.</summary>
        private void TakeAnchors()
        {
            if (armAnchors != null)
                return;
            armCount = Layout.Arms.Count;
            armPlaces = new List<KeyValuePair<double, string>>[armCount];
            for (var arm = 0; arm < armCount; arm++)
            {
                var profile = Layout.Arms[arm].Profile;
                if (profile != null)
                    armPlaces[arm] = OmsiJunctionMarkings.Across(profile, OmsiProfileSections.Of(profile));
            }
            armAnchors = AnchorsOf(Layout).AsReadOnly();
        }

        /// <summary>
        /// The places of the arm's anchors across it (carriageway edges, lane boundaries, median edges), with their index in
        /// a row. A junction knows no lines of its profiles, so it gives no "line" places.
        /// </summary>
        public IReadOnlyList<OmsiMarkingPlace> Places(int arm)
        {
            TakeAnchors();
            var places = new List<OmsiMarkingPlace>();
            if (arm < 0 || arm >= armCount || armPlaces[arm] == null)
                return places;
            for (var index = 0; index < armPlaces[arm].Count; index++)
                places.Add(new OmsiMarkingPlace { Lateral = armPlaces[arm][index].Key, Kind = armPlaces[arm][index].Value, Index = index });
            return places;
        }

        /// <summary>
        /// On an arm whose carriageway band the point lies in: across within the arm's outermost places and
        /// <see cref="OmsiJunctionMarkings.LargestSnapMeters"/> beyond, along no further in than the junction's centre. Of
        /// several such arms the one the point lies least beyond the carriageway of, then the one whose axis points nearest
        /// the direction from the centre to the point; in no band at all, the arm whose axis points nearest that direction.
        /// So a click on the edge of a wide arm near its mouth stays on that arm even where a narrower neighbour's axis
        /// points nearer. At the centre itself every band holds the point and the direction counts as 0°, so it goes to the
        /// arm pointing nearest north. Arms without a profile have no carriageway and take no point.
        /// </summary>
        public bool Locate(double x, double y, out int arm, out double along, out double across)
        {
            arm = -1;
            along = across = 0.0;
            if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y))
                return false;
            TakeAnchors();
            var bearing = Math.Atan2(x, y) * 180.0 / Math.PI;
            var bestTurn = double.MaxValue;
            var bandArm = -1;
            var bandBeyond = double.MaxValue;
            var bandTurn = double.MaxValue;
            for (var candidate = 0; candidate < Layout.Arms.Count; candidate++)
            {
                if (Layout.Arms[candidate].Profile == null)
                    continue;
                var turn = Math.Abs(Math.IEEERemainder(bearing - Layout.Arms[candidate].HeadingDegrees, 360.0));
                if (turn < bestTurn)
                {
                    bestTurn = turn;
                    arm = candidate;
                }
                var beyond = BeyondBand(candidate, x, y);
                if (beyond < 0.0)
                    continue;
                if (beyond < bandBeyond - 1e-9 || Math.Abs(beyond - bandBeyond) <= 1e-9 && turn < bandTurn)
                {
                    bandArm = candidate;
                    bandBeyond = beyond;
                    bandTurn = turn;
                }
            }
            if (bandArm >= 0)
                arm = bandArm;
            return arm >= 0 && LocateOn(arm, x, y, out along, out across);
        }

        /// <summary>
        /// How far a point lies across beyond the outermost places of an arm, 0 within them; -1 where it lies outside the
        /// arm's band: further across than <see cref="OmsiJunctionMarkings.LargestSnapMeters"/> beyond them, further in
        /// than the junction's centre, or on an arm without places.
        /// </summary>
        private double BeyondBand(int arm, double x, double y)
        {
            var places = armPlaces[arm];
            if (places == null || places.Count == 0 || !LocateOn(arm, x, y, out var along, out var across) || along < -Layout.Arms[arm].Mouth)
                return -1.0;
            var beyond = Math.Max(0.0, Math.Max(places[0].Key - across, across - places[places.Count - 1].Key));
            return beyond <= OmsiJunctionMarkings.LargestSnapMeters ? beyond : -1.0;
        }

        /// <summary>On the straight axis of the arm, measured from its mouth; the inverse of <see cref="Place"/>.</summary>
        public bool LocateOn(int arm, double x, double y, out double along, out double across)
        {
            along = across = 0.0;
            if (arm < 0 || arm >= Layout.Arms.Count || Layout.Arms[arm].Profile == null || double.IsNaN(x) || double.IsInfinity(x) ||
                double.IsNaN(y) || double.IsInfinity(y))
                return false;
            var junctionArm = Layout.Arms[arm];
            var heading = junctionArm.HeadingDegrees * Math.PI / 180.0;
            along = Math.Sin(heading) * x + Math.Cos(heading) * y - junctionArm.Mouth;
            across = Math.Cos(heading) * x - Math.Sin(heading) * y;
            return true;
        }

        /// <summary>
        /// On the straight axis of the arm, measured from its mouth (<see cref="OmsiJunctionArm.Mouth"/>), as the anchors of
        /// the arm lie. False for an arm the layout does not have or one without a profile, which has no carriageway.
        /// </summary>
        public bool Place(int arm, double along, double across, out double x, out double y, out double inwardDegrees)
        {
            x = y = inwardDegrees = 0.0;
            if (arm < 0 || arm >= Layout.Arms.Count || Layout.Arms[arm].Profile == null || double.IsNaN(along) || double.IsInfinity(along) ||
                double.IsNaN(across) || double.IsInfinity(across))
                return false;
            var junctionArm = Layout.Arms[arm];
            var heading = junctionArm.HeadingDegrees * Math.PI / 180.0;
            var distance = junctionArm.Mouth + along;
            x = Math.Sin(heading) * distance + Math.Cos(heading) * across;
            y = Math.Cos(heading) * distance - Math.Sin(heading) * across;
            inwardDegrees = junctionArm.HeadingDegrees + 180.0;
            return true;
        }

        /// <summary>Always null: lines between the arms of a junction take the usual way.</summary>
        public List<double[]> Route(OmsiMarkingAnchor from, OmsiMarkingAnchor to)
        {
            return null;
        }

        /// <summary>Always null: a junction is flat, its anchors carry the height of the carriageway.</summary>
        public double? SurfaceHeight(double x, double y)
        {
            return null;
        }

        /// <summary>In the arm's frame lanes against the profile's direction run in.</summary>
        public bool RunsIn(OmsiMarkingAnchor from, OmsiMarkingAnchor to)
        {
            if (from == null || to == null || from.Arm < 0 || from.Arm >= Layout.Arms.Count || Layout.Arms[from.Arm].Profile == null)
                return true;
            var middle = (from.Lateral + to.Lateral) / 2.0;
            OmsiSplineLane nearest = null;
            foreach (var lane in Layout.Arms[from.Arm].Profile.Lanes)
                if (lane.Kind == 0 && Math.Abs(lane.X - middle) <= OmsiJunctionMarkings.HalfWidth(lane) &&
                    (nearest == null || Math.Abs(lane.X - middle) < Math.Abs(nearest.X - middle)))
                    nearest = lane;
            return nearest == null || nearest.Direction != 0;
        }

        /// <summary><see cref="OmsiJunctionMarkings.ArrowReachMeters"/> beyond the arm's end of the junction.</summary>
        public double ArrowReach(int arm)
        {
            var junctionArm = Layout.Arms[arm];
            return OmsiJunctionMarkings.ArrowReachMeters + Math.Max(0.0, junctionArm.Length - junctionArm.Mouth - OmsiJunctionLayout.ArmExtension);
        }

        /// <summary>
        /// The anchors of a junction's arms, in the order of its connection points: on each arm its carriageway edges, the
        /// boundaries between neighbouring lanes and the edges of a median, at the arm's end and at its mouth.
        /// </summary>
        internal static List<OmsiMarkingAnchor> AnchorsOf(OmsiJunctionLayout layout)
        {
            var anchors = new List<OmsiMarkingAnchor>();
            for (var arm = 0; arm < layout.Arms.Count; arm++)
            {
                var junctionArm = layout.Arms[arm];
                if (junctionArm.Profile == null)
                    continue;
                var section = OmsiProfileSections.Of(junctionArm.Profile);
                var across = OmsiJunctionMarkings.Across(junctionArm.Profile, section);
                var heading = junctionArm.HeadingDegrees * Math.PI / 180.0;
                for (var row = 0; row < 2; row++)
                {
                    // The stop line of an arm with a crossing lies before the crossing, not at the mouth.
                    var along = row == 0 ? junctionArm.Mouth + OmsiJunctionLayout.ArmExtension : junctionArm.StopLineAlong > 0.0 ? junctionArm.StopLineAlong : junctionArm.Mouth;
                    for (var index = 0; index < across.Count; index++)
                        anchors.Add(new OmsiMarkingAnchor
                        {
                            Arm = arm, Row = row, Index = index, Lateral = across[index].Key,
                            X = Math.Sin(heading) * along + Math.Cos(heading) * across[index].Key,
                            Y = Math.Cos(heading) * along - Math.Sin(heading) * across[index].Key,
                            Height = section.RoadHeight, InwardDegrees = junctionArm.HeadingDegrees + 180.0, Kind = across[index].Value
                        });
                }
            }
            return anchors;
        }
    }
}
