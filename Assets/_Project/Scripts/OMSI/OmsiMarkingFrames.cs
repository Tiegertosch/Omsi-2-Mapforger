using System;
using System.Collections.Generic;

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

        /// <summary>Takes the anchors and the number of arms from the layout together, once.</summary>
        private void TakeAnchors()
        {
            if (armAnchors != null)
                return;
            armCount = Layout.Arms.Count;
            armAnchors = AnchorsOf(Layout).AsReadOnly();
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
