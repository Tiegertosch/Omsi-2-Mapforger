using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// "Auto markings" at road pieces and the cut edge line (ADR 106, markings at road pieces, stage E7): a give-way line, shark teeth or
    /// both across the side road's lanes coming in, a broken edge line across the mouth on the profile's own edge line (which the piece
    /// then cuts between the corners) or on the carriageway's edge, cycle crossings over the mouth, white or red, none at a sidewalk
    /// crossing; points, arrows and areas whose corners stay are kept.
    /// </summary>
    public sealed class OmsiRoadPieceAutoMarkingsTests
    {
        private const string MainPath = @"Splines\Test\Main.sli";
        private const string SidePath = @"Splines\Test\Side.sli";
        private const string Street = "walk 2.5 | drive 3.25 back | drive 3.25 | walk 2.5";

        /// <summary>The street with edge lines 0.2 m inside both kerbs, as the road builder draws them in white.</summary>
        private const string LinedStreet = "walk 2.5 right=solid | drive 3.25 back | drive 3.25 right=solid | walk 2.5";

        /// <summary>A1: a cycle path beyond a shoulder; the road builder draws a solid line along the carriageway's edge at the shoulder.</summary>
        private const string CycleStreet = "walk 2.5 | drive 3.25 back | drive 3.25 | shoulder 1.5 | bike 2 | shoulder 1";

        /// <summary>A1 mirrored: the cycle path beyond a shoulder left of the carriageway.</summary>
        private const string LeftCycleStreet = "shoulder 1 | bike 2 | shoulder 1.5 | drive 3.25 back | drive 3.25 | walk 2.5";

        /// <summary>Holzackerweg: a green verge, then the cycle path and the sidewalk.</summary>
        private const string VergeCycleStreet = "walk 2.5 | drive 3.25 back | drive 3.25 | shoulder 2 | bike 2 | walk 2";

        /// <summary>Holzackerweg mirrored: the sidewalk, the cycle path and the verge left of the carriageway.</summary>
        private const string LeftVergeCycleStreet = "walk 2 | bike 2 | shoulder 2 | drive 3.25 back | drive 3.25 | walk 2.5";

        private const string VergeStreet = "walk 2 | drive 3.5 back | drive 3.5 | parking 2.5 | walk 2";
        private const string NarrowSide = "drive 2.75 back | drive 2.75";
        private const string SharedSurface = "drive 3 back | drive 3";

        private const string ForeignPath = @"Splines\Test\texture\Foreign.bmp";
        private const string ForeignStreet = "walk 2.5 | drive 3.25 back tex=Foreign.bmp | drive 3.25 tex=Foreign.bmp | walk 2.5";

        private const double Centimetre = 0.01;

        private static byte[] Sli(string description)
        {
            return OmsiTextFile.Encode(OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(description)).Sli, OmsiTextEncoding.Windows1252);
        }

        private static OmsiSplineRecord Spline(double length, double radius = 0.0)
        {
            return new OmsiSplineRecord { LocalX = 120, LocalY = 80, HeadingDegrees = 30, Height = 10, EndHeight = 10, LengthMeters = length, RadiusMeters = radius };
        }

        private static OmsiRoadPieceDefinition Piece(double start, double end, double station, OmsiRoadPieceSide side, double angle)
        {
            var definition = new OmsiRoadPieceDefinition { ProfilePath = MainPath, StartStation = start, EndStation = end };
            definition.Mouths.Add(new OmsiRoadPieceMouth { Station = station, Side = side, AngleDegrees = angle, ProfilePath = SidePath });
            return definition;
        }

        private static OmsiRoadPieceModel Build(string main, string side, OmsiRoadPieceDefinition definition, OmsiSplineRecord spline,
            Func<string, byte[]> readTexture = null)
        {
            var model = OmsiRoadPieceGenerator.Build(definition, Sli(main), Sli(side), spline, null, "Test piece", null, readTexture);
            Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
            return model;
        }

        /// <summary>The piece built again with the suggestion: its markings and its edge line choice.</summary>
        private static OmsiRoadPieceModel BuildWith(string main, string side, OmsiRoadPieceDefinition definition, OmsiSplineRecord spline,
            OmsiPieceMarkingSuggestion suggestion)
        {
            var again = OmsiRoadPieceDefinition.Parse(definition.Write());
            again.SetMarkings(suggestion.Markings);
            again.Mouths[0].CutsEdgeLine = suggestion.CutEdgeLine;
            return Build(main, side, again, spline);
        }

        private static OmsiMarkingAnchor Anchor(IOmsiMarkingFrame frame, string key)
        {
            return frame.ArmAnchors.Single(anchor => anchor.Key == key);
        }

        private static List<OmsiMarkingLine> Lines(OmsiPieceMarkingSuggestion suggestion, OmsiMarkingStyle style)
        {
            return suggestion.Markings.Lines.Where(line => line.Style == style).ToList();
        }

        private static double TOf(OmsiRoadPieceModel model, double x, double y)
        {
            model.Layout.Frame.ToCurve(x, y, out _, out var t);
            return t;
        }

        private static double SOf(OmsiRoadPieceModel model, double x, double y)
        {
            model.Layout.Frame.ToCurve(x, y, out var s, out _);
            return s;
        }

        private static double UpStation(OmsiRoadPieceModel model) => model.Layout.Corners.Single(corner => corner.Upstream).MainStation;
        private static double DownStation(OmsiRoadPieceModel model) => model.Layout.Corners.Single(corner => !corner.Upstream).MainStation;

        /// <summary>
        /// Asserts the give-way row's line lies across the lanes coming in (the side profile's left lane), beyond <paramref name="clear"/>,
        /// and the row as near the main road as it can: one of its anchors on that line (at an oblique angle not one of the give-way line's).
        /// </summary>
        private static OmsiMarkingLine AssertGiveWay(OmsiRoadPieceModel model, IOmsiMarkingFrame frame, OmsiPieceMarkingSuggestion suggestion, double sigma,
            double clear)
        {
            var line = Lines(suggestion, OmsiMarkingStyle.GiveWayLine).Single();
            var from = Anchor(frame, line.From);
            var to = Anchor(frame, line.To);
            Assert.AreEqual(new[] { 2, 2 }, new[] { from.Arm, to.Arm });
            Assert.AreEqual(new[] { 1, 1 }, new[] { from.Row, to.Row });
            // The lane coming in lies left of the side arm's axis, as seen leaving the piece.
            Assert.AreEqual(-2.75, from.Lateral, Centimetre);
            Assert.AreEqual(0.0, to.Lateral, Centimetre);
            Assert.AreEqual(0.0, line.Curvature);
            Assert.GreaterOrEqual(sigma * TOf(model, from.X, from.Y), clear - Centimetre);
            Assert.GreaterOrEqual(sigma * TOf(model, to.X, to.Y), clear - Centimetre);
            var nearest = frame.ArmAnchors.Where(anchor => anchor.Arm == 2 && anchor.Row == 1).Min(anchor => sigma * TOf(model, anchor.X, anchor.Y));
            Assert.AreEqual(clear, nearest, Centimetre, "the give-way row keeps clear as near the main road as it can");
            return line;
        }

        /// <summary>Asserts the broken edge line runs from arm 0's to arm 1's row 1 at t, along the bend.</summary>
        private static void AssertBrokenEdgeLine(OmsiRoadPieceModel model, IOmsiMarkingFrame frame, OmsiPieceMarkingSuggestion suggestion, double t)
        {
            var line = Lines(suggestion, OmsiMarkingStyle.BrokenEdgeLine).Single();
            var from = Anchor(frame, line.From);
            var to = Anchor(frame, line.To);
            Assert.AreEqual(0, from.Arm);
            Assert.AreEqual(1, to.Arm);
            Assert.AreEqual(1, from.Row);
            Assert.AreEqual(1, to.Row);
            Assert.AreEqual(UpStation(model), SOf(model, from.X, from.Y), Centimetre);
            Assert.AreEqual(DownStation(model), SOf(model, to.X, to.Y), Centimetre);
            foreach (var point in OmsiJunctionMarkings.Path(frame, frame.ArmAnchors, line))
                Assert.AreEqual(t, TOf(model, point[0], point[1]), Centimetre, "the broken edge line follows the main road");
        }

        // ---- The mouth's lines ----

        [TestCase(0.0, OmsiRoadPieceSide.Right, 90.0)]
        [TestCase(0.0, OmsiRoadPieceSide.Left, 90.0)]
        [TestCase(0.0, OmsiRoadPieceSide.Right, 45.0)]
        [TestCase(0.0, OmsiRoadPieceSide.Left, 135.0)]
        [TestCase(150.0, OmsiRoadPieceSide.Right, 135.0)]
        [TestCase(150.0, OmsiRoadPieceSide.Left, 45.0)]
        [TestCase(-150.0, OmsiRoadPieceSide.Right, 90.0)]
        [TestCase(-150.0, OmsiRoadPieceSide.Left, 135.0)]
        public void AMouthGetsAGiveWayLineAndABrokenEdgeLineOnTheProfilesEdgeLineWhichIsCut(double radius, OmsiRoadPieceSide side, double angle)
        {
            var definition = Piece(0, 80, 40, side, angle);
            var model = Build(LinedStreet, NarrowSide, definition, Spline(100, radius));
            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;

            var suggestion = OmsiRoadPieceMarkings.Suggest(model, null);
            Assert.IsTrue(suggestion.CutEdgeLine, "the road builder's edge line is cut at the mouth");
            CollectionAssert.IsEmpty(suggestion.Warnings);
            Assert.AreEqual(0, suggestion.ReplacedLines);
            Assert.AreEqual(2, suggestion.Markings.Lines.Count, "a give-way line and a broken edge line, no cycle crossing, no arrows");
            CollectionAssert.IsEmpty(suggestion.Markings.Arrows);
            AssertGiveWay(model, frame, suggestion, sigma, 3.25);
            AssertBrokenEdgeLine(model, frame, suggestion, sigma * 3.05);
        }

        [Test]
        public void WithoutAnEdgeLineOfItsOwnTheBrokenEdgeLineLiesOnTheCarriagewaysEdgeAndNothingIsCut()
        {
            foreach (var side in new[] { OmsiRoadPieceSide.Right, OmsiRoadPieceSide.Left })
            {
                var model = Build(Street, NarrowSide, Piece(10, 90, 40, side, 70), Spline(100, 150));
                var frame = OmsiRoadPieceMarkingFrame.Of(model);
                var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
                var suggestion = OmsiRoadPieceMarkings.Suggest(model, null);
                Assert.IsFalse(suggestion.CutEdgeLine);
                CollectionAssert.IsEmpty(suggestion.Warnings, "no texture was read, so none is known to carry a line");
                AssertBrokenEdgeLine(model, frame, suggestion, sigma * 3.25);
                CollectionAssert.IsEmpty(OmsiRoadPieceMarkings.EdgeLineStrips(model.MainShown, model.MainLayers, side));
            }
        }

        [Test]
        public void SharkTeethAloneLieOnTheGiveWayRowAndBesideAGiveWayLineBehindIt()
        {
            var model = Build(Street, NarrowSide, Piece(10, 90, 40, OmsiRoadPieceSide.Right, 90), Spline(100));
            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            var teethOnly = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { GiveWay = OmsiGiveWayMarking.Teeth });
            var both = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { GiveWay = OmsiGiveWayMarking.Both });
            Assert.IsEmpty(Lines(teethOnly, OmsiMarkingStyle.GiveWayLine));
            Assert.AreEqual(1, Lines(both, OmsiMarkingStyle.GiveWayLine).Count);
            var row = frame.ArmAnchors.First(anchor => anchor.Arm == 2 && anchor.Row == 1);
            frame.LocateOn(2, row.X, row.Y, out var stop, out _);

            List<double[][]> Teeth(OmsiPieceMarkingSuggestion suggestion)
            {
                var lines = suggestion.Markings.Lines;
                var anchors = OmsiJunctionMarkings.AllAnchors(frame, suggestion.Markings);
                var teeth = new List<double[][]>();
                foreach (var piece in OmsiJunctionMarkings.Pieces(frame, anchors, lines))
                    teeth.AddRange(OmsiJunctionMarkings.ToothTriangles(frame, anchors, lines, piece));
                return teeth;
            }

            var info = OmsiMarkingStyleInfo.Of(OmsiMarkingStyle.SharkTeeth);
            var behind = OmsiMarkingStyleInfo.Of(OmsiMarkingStyle.GiveWayLine).Width / 2.0 + OmsiJunctionMarkings.TeethClearance;
            foreach (var (teeth, start) in new[] { (Teeth(teethOnly), stop), (Teeth(both), stop + behind) })
            {
                Assert.AreEqual(4, teeth.Count, "2.75 m of lane holds four teeth");
                foreach (var tooth in teeth)
                {
                    // Bases on their line, tips out along the side arm, towards the traffic giving way.
                    frame.LocateOn(2, tooth[0][0], tooth[0][1], out var baseA, out _);
                    frame.LocateOn(2, tooth[1][0], tooth[1][1], out var baseB, out _);
                    frame.LocateOn(2, tooth[2][0], tooth[2][1], out var tip, out _);
                    Assert.AreEqual(start, baseA, 1e-6);
                    Assert.AreEqual(start, baseB, 1e-6);
                    Assert.AreEqual(start + info.Width, tip, 1e-6);
                }
            }
            // Built in, both lie in the white markings.
            var built = BuildWith(Street, NarrowSide, Piece(10, 90, 40, OmsiRoadPieceSide.Right, 90), Spline(100), both);
            Assert.IsTrue(built.Meshes.Any(mesh => mesh.Texture == OmsiJunctionMarkings.WhiteTexture && mesh.Triangles.Count > 0));
        }

        // ---- Cycle crossings ----

        [TestCase(0.0, OmsiRoadPieceSide.Right, 60.0)]
        [TestCase(150.0, OmsiRoadPieceSide.Right, 90.0)]
        [TestCase(-150.0, OmsiRoadPieceSide.Right, 120.0)]
        public void A1ACyclePathOverTheMouthGetsACycleCrossingWithTheGiveWayLineBehindIt(double radius, OmsiRoadPieceSide side, double angle)
        {
            var definition = Piece(10, 90, 40, side, angle);
            var model = Build(CycleStreet, NarrowSide, definition, Spline(100, radius));
            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            var band = model.Layout.Shapes.Single(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth && !shape.Raised);
            var cycle = model.MainLayers.ByIndex(band.LayerIndex);

            var suggestion = OmsiRoadPieceMarkings.Suggest(model, null);
            var crossing = Lines(suggestion, OmsiMarkingStyle.CycleCrossing);
            Assert.AreEqual(2, crossing.Count);
            // On the band's inner and outer edge, from arm 0's corner to arm 1's, along the bend.
            foreach (var (line, t) in new[] { (crossing[0], cycle.Left), (crossing[1], cycle.Right) })
            {
                Assert.AreEqual(0, Anchor(frame, line.From).Arm);
                Assert.AreEqual(1, Anchor(frame, line.To).Arm);
                Assert.AreEqual(2, Anchor(frame, line.From).Row);
                Assert.AreEqual(2, Anchor(frame, line.To).Row);
                // The frame takes the corners from the band's ring, which lies on its edge to 2 cm in a bend.
                foreach (var point in OmsiJunctionMarkings.Path(frame, frame.ArmAnchors, line))
                    Assert.AreEqual(t, TOf(model, point[0], point[1]), 0.02);
            }
            // The give-way line lies behind the crossing; the broken edge line on the carriageway's edge line at the shoulder, cut.
            AssertGiveWay(model, frame, suggestion, 1.0, cycle.Right + OmsiRoadPieceMarkingFrame.CycleCrossingClearance);
            Assert.IsTrue(suggestion.CutEdgeLine);
            AssertBrokenEdgeLine(model, frame, suggestion, 2.25);
            // White by default (F5): no area.
            CollectionAssert.IsEmpty(suggestion.Markings.Areas);
            var built = BuildWith(CycleStreet, NarrowSide, definition, Spline(100, radius), suggestion);
            Assert.IsFalse(built.Meshes.Any(mesh => mesh.Texture == OmsiJunctionMarkings.RedTexture));
        }

        [TestCase(0.0, 120.0)]
        [TestCase(150.0, 90.0)]
        [TestCase(-150.0, 60.0)]
        public void A1OnTheLeftACycleCrossingRedOrWhiteLiesOnTheBandWithTheGiveWayLineBehindIt(double radius, double angle)
        {
            var definition = Piece(10, 90, 40, OmsiRoadPieceSide.Left, angle);
            var model = Build(LeftCycleStreet, NarrowSide, definition, Spline(100, radius));
            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            var band = model.Layout.Shapes.Single(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth && !shape.Raised);
            var cycle = model.MainLayers.ByIndex(band.LayerIndex);
            Assert.Less(cycle.Right, 0.0, "the cycle path lies left of the main road's axis");

            var suggestion = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { RedCycleCrossing = true });
            CollectionAssert.IsEmpty(suggestion.Warnings);
            var crossing = Lines(suggestion, OmsiMarkingStyle.CycleCrossing);
            Assert.AreEqual(2, crossing.Count);
            // The edge nearer the main road first: on the left that is the band's right edge.
            foreach (var (line, t) in new[] { (crossing[0], cycle.Right), (crossing[1], cycle.Left) })
            {
                Assert.AreEqual(new[] { 0, 1 }, new[] { Anchor(frame, line.From).Arm, Anchor(frame, line.To).Arm });
                Assert.AreEqual(new[] { 2, 2 }, new[] { Anchor(frame, line.From).Row, Anchor(frame, line.To).Row });
                foreach (var point in OmsiJunctionMarkings.Path(frame, frame.ArmAnchors, line))
                    Assert.AreEqual(t, TOf(model, point[0], point[1]), 0.02);
            }
            AssertGiveWay(model, frame, suggestion, -1.0, -cycle.Left + OmsiRoadPieceMarkingFrame.CycleCrossingClearance);
            Assert.IsTrue(suggestion.CutEdgeLine);
            AssertBrokenEdgeLine(model, frame, suggestion, -2.25);

            // The red area: arm 0's inner and outer corner, then arm 1's outer and inner one, as on the right.
            var area = suggestion.Markings.Areas.Single();
            Assert.AreEqual(OmsiMarkingFill.Red, area.Fill);
            CollectionAssert.AreEqual(new[] { crossing[0].From, crossing[1].From, crossing[1].To, crossing[0].To }, area.Corners);
            var built = BuildWith(LeftCycleStreet, NarrowSide, definition, Spline(100, radius), suggestion);
            Assert.IsTrue(built.Meshes.Any(mesh => mesh.Texture == OmsiJunctionMarkings.RedTexture && mesh.Triangles.Count > 0));
            var white = OmsiRoadPieceMarkings.Suggest(model, suggestion.Markings);
            CollectionAssert.IsEmpty(white.Markings.Areas);
            Assert.AreEqual(1, white.RemovedAreas);
        }

        [Test]
        public void AMouthOnTheOtherSideOfACycleStreetGetsNoCycleCrossing()
        {
            var model = Build(CycleStreet, NarrowSide, Piece(10, 90, 40, OmsiRoadPieceSide.Left, 90), Spline(100));
            var suggestion = OmsiRoadPieceMarkings.Suggest(model, null);
            Assert.IsEmpty(Lines(suggestion, OmsiMarkingStyle.CycleCrossing));
            AssertBrokenEdgeLine(model, OmsiRoadPieceMarkingFrame.Of(model), suggestion, -4.25);
        }

        [Test]
        public void HolzackerwegACycleCrossingSetBackBehindAVergeLiesOnTheBandAsLaidOut()
        {
            var definition = Piece(0, 100, 50, OmsiRoadPieceSide.Right, 90);
            var layers = OmsiCrossSectionLayers.Classify(Sli(VergeCycleStreet), MainPath, false);
            var bike = layers.RightSide.First(layer => layer.Kind == OmsiLayerKind.CyclePath);
            definition.Mouths[0].UpstreamLayers.Set(bike, OmsiLayerBehaviour.ContinuesAcross, 3.0);
            definition.Mouths[0].DownstreamLayers.Set(bike, OmsiLayerBehaviour.ContinuesAcross, 3.0);
            var model = Build(VergeCycleStreet, NarrowSide, definition, Spline(120));
            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            var band = model.Layout.Shapes.Single(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth && !shape.Raised);
            var shift = band.Shift(model.Layout.Frame.MouthStation);
            Assert.AreEqual(3.0, shift, Centimetre, "the band is set back over the mouth");

            var suggestion = OmsiRoadPieceMarkings.Suggest(model, null);
            var crossing = Lines(suggestion, OmsiMarkingStyle.CycleCrossing);
            Assert.AreEqual(2, crossing.Count);
            // Each line runs along the band's edge as laid out, set back: every point lies on the ring of the band's shape.
            foreach (var line in crossing)
                foreach (var point in OmsiJunctionMarkings.Path(frame, frame.ArmAnchors, line))
                {
                    var nearest = double.MaxValue;
                    for (var index = 0; index < band.Points.Count; index++)
                    {
                        var a = band.Points[index];
                        var b = band.Points[(index + 1) % band.Points.Count];
                        nearest = Math.Min(nearest, Distance(point[0], point[1], a.X, a.Y, b.X, b.Y));
                    }
                    Assert.Less(nearest, 0.02, line.From + "-" + line.To + " leaves the band's edge");
                }
            var outer = band.Points.Max(point => point.T);
            AssertGiveWay(model, frame, suggestion, 1.0, outer + OmsiRoadPieceMarkingFrame.CycleCrossingClearance);
        }

        [Test]
        public void HolzackerwegOnTheLeftACycleCrossingSetBackBehindAVergeLiesOnTheBandAsLaidOut()
        {
            var definition = Piece(0, 100, 50, OmsiRoadPieceSide.Left, 90);
            var layers = OmsiCrossSectionLayers.Classify(Sli(LeftVergeCycleStreet), MainPath, false);
            var bike = layers.LeftSide.First(layer => layer.Kind == OmsiLayerKind.CyclePath);
            definition.Mouths[0].UpstreamLayers.Set(bike, OmsiLayerBehaviour.ContinuesAcross, 3.0);
            definition.Mouths[0].DownstreamLayers.Set(bike, OmsiLayerBehaviour.ContinuesAcross, 3.0);
            var model = Build(LeftVergeCycleStreet, NarrowSide, definition, Spline(120));
            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            var band = model.Layout.Shapes.Single(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth && !shape.Raised);
            Assert.AreEqual(3.0, Math.Abs(band.Shift(model.Layout.Frame.MouthStation)), Centimetre, "the band is set back over the mouth");

            var suggestion = OmsiRoadPieceMarkings.Suggest(model, null);
            CollectionAssert.IsEmpty(suggestion.Warnings);
            var crossing = Lines(suggestion, OmsiMarkingStyle.CycleCrossing);
            Assert.AreEqual(2, crossing.Count);
            foreach (var line in crossing)
                foreach (var point in OmsiJunctionMarkings.Path(frame, frame.ArmAnchors, line))
                {
                    var nearest = double.MaxValue;
                    for (var index = 0; index < band.Points.Count; index++)
                    {
                        var a = band.Points[index];
                        var b = band.Points[(index + 1) % band.Points.Count];
                        nearest = Math.Min(nearest, Distance(point[0], point[1], a.X, a.Y, b.X, b.Y));
                    }
                    Assert.Less(nearest, 0.02, line.From + "-" + line.To + " leaves the band's edge");
                }
            // The inner line nearer the main road than the outer one.
            Assert.Greater(TOf(model, Anchor(frame, crossing[0].From).X, Anchor(frame, crossing[0].From).Y),
                TOf(model, Anchor(frame, crossing[1].From).X, Anchor(frame, crossing[1].From).Y));
            var outer = -band.Points.Min(point => point.T);
            AssertGiveWay(model, frame, suggestion, -1.0, outer + OmsiRoadPieceMarkingFrame.CycleCrossingClearance);
        }

        private static OmsiMarkingAnchor RowAnchor(int arm, int row, int index, double lateral)
        {
            return new OmsiMarkingAnchor { Arm = arm, Row = row, Index = index, Lateral = lateral, Kind = "edge" };
        }

        [Test]
        public void CycleCrossingsPairOnlyWhenBothArmsHaveTheSameEvenNumberOfCorners()
        {
            // On the right (sigma 1), away from the main road is -lateral on arm 0 and lateral on arm 1.
            var matched = new List<OmsiMarkingAnchor> { RowAnchor(0, 2, 0, -6.0), RowAnchor(0, 2, 1, -4.0), RowAnchor(1, 2, 1, 6.0), RowAnchor(1, 2, 0, 4.0) };
            var warnings = new List<string>();
            var bands = OmsiRoadPieceMarkings.CycleCrossings(matched, 1.0, warnings);
            CollectionAssert.IsEmpty(warnings);
            Assert.AreEqual(new[] { "0.2.1", "0.2.0", "1.2.0", "1.2.1" }, bands.Single().Select(anchor => anchor.Key).ToArray());

            CollectionAssert.IsEmpty(OmsiRoadPieceMarkings.CycleCrossings(new List<OmsiMarkingAnchor>(), 1.0, warnings));
            CollectionAssert.IsEmpty(warnings, "no cycle path, nothing to report");

            // Three corners on arm 1 against two on arm 0, and three on each: no pairing by index.
            var uneven = new List<OmsiMarkingAnchor>(matched) { RowAnchor(1, 2, 2, 8.0) };
            var odd = new List<OmsiMarkingAnchor>(uneven) { RowAnchor(0, 2, 2, -8.0) };
            Assert.AreEqual(new[] { 3, 3 }, new[] { odd.Count(anchor => anchor.Arm == 0), odd.Count(anchor => anchor.Arm == 1) });
            foreach (var anchors in new[] { uneven, odd })
            {
                warnings.Clear();
                CollectionAssert.IsEmpty(OmsiRoadPieceMarkings.CycleCrossings(anchors, 1.0, warnings));
                CollectionAssert.AreEqual(new[] { OmsiRoadPieceMarkings.UnmatchedCycleCrossingWarning }, warnings);
            }
        }

        private static double Distance(double x, double y, double ax, double ay, double bx, double by)
        {
            double dx = bx - ax, dy = by - ay;
            var length = dx * dx + dy * dy;
            var share = length < 1e-12 ? 0.0 : Math.Max(0.0, Math.Min(1.0, ((x - ax) * dx + (y - ay) * dy) / length));
            return Math.Sqrt(Math.Pow(x - ax - dx * share, 2) + Math.Pow(y - ay - dy * share, 2));
        }

        [Test]
        public void BeuthenerStrasseARedCycleCrossingIsASwitchAndAutoDoesNotPileItUp()
        {
            var definition = Piece(10, 90, 40, OmsiRoadPieceSide.Right, 90);
            var model = Build(CycleStreet, NarrowSide, definition, Spline(100));
            var red = new OmsiPieceMarkingOptions { RedCycleCrossing = true };

            var first = OmsiRoadPieceMarkings.Suggest(model, null, red);
            var area = first.Markings.Areas.Single();
            Assert.AreEqual(OmsiMarkingFill.Red, area.Fill);
            var crossing = Lines(first, OmsiMarkingStyle.CycleCrossing);
            // Its corners: arm 0's inner and outer corner, then arm 1's outer and inner one, so its sides follow the two lines.
            CollectionAssert.AreEqual(new[] { crossing[0].From, crossing[1].From, crossing[1].To, crossing[0].To }, area.Corners);
            var built = BuildWith(CycleStreet, NarrowSide, definition, Spline(100), first);
            Assert.IsTrue(built.Meshes.Any(mesh => mesh.Texture == OmsiJunctionMarkings.RedTexture && mesh.Triangles.Count > 0));
            Assert.IsTrue(built.Generated.Files.ContainsKey("texture\\" + OmsiJunctionMarkings.RedTexture));

            // Again with red: still one area. Without red: the red crossing goes.
            var again = OmsiRoadPieceMarkings.Suggest(model, first.Markings, red);
            Assert.AreEqual(1, again.Markings.Areas.Count);
            Assert.AreEqual(0, again.RemovedAreas);
            Assert.AreEqual(first.Markings.Lines.Count, again.ReplacedLines);
            var white = OmsiRoadPieceMarkings.Suggest(model, first.Markings, new OmsiPieceMarkingOptions());
            CollectionAssert.IsEmpty(white.Markings.Areas);
            Assert.AreEqual(1, white.RemovedAreas);
        }

        [Test]
        public void A3ASidewalkCrossingGetsTheGiveWayLineAtTheMainCarriagewaysEdgeAndNoCycleCrossing()
        {
            var definition = Piece(20, 80, 40, OmsiRoadPieceSide.Right, 90);
            var layers = OmsiCrossSectionLayers.Classify(Sli(VergeStreet), MainPath, false);
            var sidewalk = layers.RightSide.First(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            definition.Mouths[0].UpstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross);
            definition.Mouths[0].DownstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross);
            var model = Build(VergeStreet, SharedSurface, definition, Spline(120));
            Assert.IsNotNull(model.Layout.Crossing, "a sidewalk crossing (Gehwegüberfahrt)");
            var frame = OmsiRoadPieceMarkingFrame.Of(model);

            var suggestion = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { RedCycleCrossing = true });
            Assert.IsEmpty(Lines(suggestion, OmsiMarkingStyle.CycleCrossing));
            CollectionAssert.IsEmpty(suggestion.Markings.Areas);
            var edge = OmsiRoadPieceMarkings.MouthEdge(model.MainShown, model.MainLayers, 1.0);
            var line = Lines(suggestion, OmsiMarkingStyle.GiveWayLine).Single();
            var nearest = frame.ArmAnchors.Where(anchor => anchor.Arm == 2 && anchor.Row == 1).Min(anchor => TOf(model, anchor.X, anchor.Y));
            Assert.AreEqual(edge, nearest, Centimetre);
            // The side road's lane coming in is its left one.
            Assert.AreEqual(-3.0, Anchor(frame, line.From).Lateral, Centimetre);
            Assert.AreEqual(0.0, Anchor(frame, line.To).Lateral, Centimetre);
            BuildWith(VergeStreet, SharedSurface, definition, Spline(120), suggestion);
        }

        // ---- The cut edge line ----

        /// <summary>
        /// The triangles of the profile's own line strips (in the road builder's line textures, not the piece's own markings), each as the
        /// least and greatest s and the middle t of its corners.
        /// </summary>
        private static List<double[]> ProfileLineTriangles(OmsiRoadPieceModel model)
        {
            var triangles = new List<double[]>();
            foreach (var mesh in model.Meshes)
            {
                if (!mesh.Texture.StartsWith("MapWorks_marking", StringComparison.OrdinalIgnoreCase) || model.Generated.Files.ContainsKey("texture\\" + mesh.Texture))
                    continue;
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                {
                    double low = double.MaxValue, high = double.MinValue, t = 0.0;
                    for (var corner = 0; corner < 3; corner++)
                    {
                        var vertex = mesh.Triangles[index + corner];
                        model.Layout.Frame.ToCurve(mesh.Positions[vertex * 3], mesh.Positions[vertex * 3 + 2], out var s, out var each);
                        low = Math.Min(low, s);
                        high = Math.Max(high, s);
                        t += each / 3.0;
                    }
                    triangles.Add(new[] { low, high, t });
                }
            }
            return triangles;
        }

        [TestCase(0.0, OmsiRoadPieceSide.Right, 90.0)]
        [TestCase(150.0, OmsiRoadPieceSide.Left, 45.0)]
        [TestCase(-150.0, OmsiRoadPieceSide.Right, 135.0)]
        public void TheCutEdgeLineStopsAtTheCornersAndTheBrokenEdgeLineLiesWhereItWas(double radius, OmsiRoadPieceSide side, double angle)
        {
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            var definition = Piece(0, 80, 40, side, angle);
            var kept = Build(LinedStreet, NarrowSide, definition, Spline(100, radius));
            var up = UpStation(kept);
            var down = DownStation(kept);
            var middle = (up + down) / 2.0;
            bool Covers(double[] triangle, double s) => triangle[0] < s && triangle[1] > s;
            bool OnMouthSide(double[] triangle) => Math.Abs(triangle[2] - sigma * 3.05) < 0.2;
            Assert.IsTrue(ProfileLineTriangles(kept).Any(triangle => Covers(triangle, middle) && OnMouthSide(triangle)), "kept, the edge line runs across the mouth");

            var suggestion = OmsiRoadPieceMarkings.Suggest(kept, null);
            // Only the broken edge line, so the piece's own white mesh is that line alone.
            suggestion.Markings.Lines.RemoveAll(line => line.Style != OmsiMarkingStyle.BrokenEdgeLine);
            var cut = BuildWith(LinedStreet, NarrowSide, definition, Spline(100, radius), suggestion);
            StringAssert.Contains(" edgeline=cut\r\n", cut.Generated.Sco);
            var lines = ProfileLineTriangles(cut).FindAll(OnMouthSide);
            Assert.IsFalse(lines.Any(triangle => triangle[1] > up + 0.01 && triangle[0] < down - 0.01), "cut, the edge line stops at the corners");
            Assert.AreEqual(up, lines.Where(triangle => triangle[0] < middle).Max(triangle => triangle[1]), Centimetre, "it reaches the upstream corner");
            Assert.AreEqual(down, lines.Where(triangle => triangle[1] > middle).Min(triangle => triangle[0]), Centimetre, "it starts again at the downstream corner");
            // The far side's line runs on.
            Assert.IsTrue(ProfileLineTriangles(cut).Any(triangle => Covers(triangle, middle) && Math.Abs(triangle[2] + sigma * 3.05) < 0.2));

            // The broken edge line of the piece's own markings lies where the cut line was, between the corners.
            var own = cut.Meshes.Single(mesh => mesh.Texture.StartsWith("MapWorks_marking_white", StringComparison.OrdinalIgnoreCase) &&
                                               cut.Generated.Files.ContainsKey("texture\\" + mesh.Texture));
            var half = OmsiMarkingStyleInfo.Of(OmsiMarkingStyle.BrokenEdgeLine).Width / 2.0;
            var onIt = 0;
            for (var index = 0; index < own.Positions.Count; index += 3)
            {
                cut.Layout.Frame.ToCurve(own.Positions[index], own.Positions[index + 2], out var s, out var t);
                onIt++;
                Assert.AreEqual(half, Math.Abs(t - sigma * 3.05), Centimetre);
                Assert.GreaterOrEqual(s, up - Centimetre);
                Assert.LessOrEqual(s, down + Centimetre);
            }
            Assert.Greater(onIt, 8);
        }

        [Test]
        public void CuttingAPieceWithoutAnEdgeLineOfItsOwnChangesOnlyTheToken()
        {
            var keep = Piece(10, 90, 40, OmsiRoadPieceSide.Right, 70);
            var cut = Piece(10, 90, 40, OmsiRoadPieceSide.Right, 70);
            cut.Mouths[0].CutsEdgeLine = true;
            var kept = Build(Street, NarrowSide, keep, Spline(100, 150));
            var cutModel = Build(Street, NarrowSide, cut, Spline(100, 150));
            Assert.AreEqual(kept.Generated.Model, cutModel.Generated.Model);
            Assert.AreEqual(kept.Generated.Sco.Replace("length=auto\r\n", "length=auto edgeline=cut\r\n"), cutModel.Generated.Sco);
        }

        [Test]
        public void KeepingTheEdgeLineLeavesTheBrokenEdgeLineOut()
        {
            var model = Build(LinedStreet, NarrowSide, Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90), Spline(100));
            var suggestion = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { CutEdgeLine = false });
            Assert.IsFalse(suggestion.CutEdgeLine);
            Assert.IsEmpty(Lines(suggestion, OmsiMarkingStyle.BrokenEdgeLine));
            Assert.AreEqual(1, Lines(suggestion, OmsiMarkingStyle.GiveWayLine).Count);
        }

        [Test]
        public void WithoutAnchorsOnTheEdgeLineTheBrokenEdgeLineFallsBackToTheEdgeAndWithoutAnyTheEdgeLineIsKept()
        {
            // Arm 0 leaves the piece against s, so the mouth's side at t lies at lateral -t there and at t on arm 1.
            var anchors = new List<OmsiMarkingAnchor>
            {
                RowAnchor(0, 1, 0, -3.25), RowAnchor(0, 1, 1, -3.05), RowAnchor(1, 1, 0, 3.25), RowAnchor(1, 1, 1, 3.05)
            };
            var lines = new List<OmsiMarkingLine>();
            var warnings = new List<string>();
            Assert.IsTrue(OmsiRoadPieceMarkings.LayBrokenEdgeLine(anchors, 3.05, 3.25, lines, warnings), "on the profile's own line, cut");
            Assert.AreEqual(new[] { "0.1.1", "1.1.1" }, new[] { lines.Single().From, lines.Single().To });
            Assert.AreEqual(OmsiMarkingStyle.BrokenEdgeLine, lines.Single().Style);

            // Arm 1 has no anchor on the profile's line: the carriageway's edge, the profile's line still cut under it.
            var edgeOnly = anchors.Where(anchor => !(anchor.Arm == 1 && anchor.Index == 1)).ToList();
            lines.Clear();
            Assert.IsTrue(OmsiRoadPieceMarkings.LayBrokenEdgeLine(edgeOnly, 3.05, 3.25, lines, warnings));
            Assert.AreEqual(new[] { "0.1.0", "1.1.0" }, new[] { lines.Single().From, lines.Single().To });
            CollectionAssert.IsEmpty(warnings);

            // Without an edge line of its own the piece cuts nothing.
            lines.Clear();
            Assert.IsFalse(OmsiRoadPieceMarkings.LayBrokenEdgeLine(anchors, null, 3.25, lines, warnings));
            Assert.AreEqual("0.1.0", lines.Single().From);

            // Neither place on both arms: no broken edge line, and the profile's edge line is kept rather than leave a gap.
            var none = anchors.Where(anchor => anchor.Arm == 0).ToList();
            lines.Clear();
            Assert.IsFalse(OmsiRoadPieceMarkings.LayBrokenEdgeLine(none, 3.05, 3.25, lines, warnings));
            CollectionAssert.IsEmpty(lines);
            CollectionAssert.AreEqual(new[] { OmsiRoadPieceMarkings.NoEdgeAnchorWarning }, warnings);
        }

        // ---- Foreign profiles ----

        /// <summary>A grey 64 × 16 BMP; with <paramref name="lined"/> white columns at both edges, as an edge line painted into the asphalt.</summary>
        private static byte[] Texture(bool lined)
        {
            const int width = 64, height = 16;
            var pixels = new byte[width * height * 3];
            for (var row = 0; row < height; row++)
                for (var column = 0; column < width; column++)
                {
                    var value = 60 + (row * 7 + column * 13) % 17;
                    if (lined && (column < 3 || column >= width - 3))
                        value = 235;
                    var at = (row * width + column) * 3;
                    pixels[at] = pixels[at + 1] = pixels[at + 2] = (byte)value;
                }
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(Encoding.ASCII.GetBytes("BM"));
                writer.Write(54 + pixels.Length);
                writer.Write(0);
                writer.Write(54);
                writer.Write(40);
                writer.Write(width);
                writer.Write(height);
                writer.Write((short)1);
                writer.Write((short)24);
                writer.Write(0);
                writer.Write(pixels.Length);
                writer.Write(2835);
                writer.Write(2835);
                writer.Write(0);
                writer.Write(0);
                writer.Write(pixels);
                return stream.ToArray();
            }
        }

        [Test]
        public void AnEdgeLinePaintedIntoTheTextureCannotBeCutAndIsReported()
        {
            foreach (var side in new[] { OmsiRoadPieceSide.Right, OmsiRoadPieceSide.Left })
                foreach (var lined in new[] { true, false })
                {
                    var texture = Texture(lined);
                    var model = Build(ForeignStreet, NarrowSide, Piece(10, 90, 40, side, 90), Spline(100),
                        path => string.Equals(path, ForeignPath, StringComparison.OrdinalIgnoreCase) ? texture : null);
                    var suggestion = OmsiRoadPieceMarkings.Suggest(model, null);
                    Assert.IsFalse(suggestion.CutEdgeLine);
                    if (lined)
                        CollectionAssert.AreEqual(new[] { OmsiRoadPieceMarkings.TextureEdgeLineWarning }, suggestion.Warnings, side.ToString());
                    else
                        CollectionAssert.IsEmpty(suggestion.Warnings, side.ToString());
                    // The broken edge line lies on the carriageway's edge all the same.
                    AssertBrokenEdgeLine(model, OmsiRoadPieceMarkingFrame.Of(model), suggestion, side == OmsiRoadPieceSide.Right ? 3.25 : -3.25);
                }
        }

        // ---- What Auto keeps ----

        [Test]
        public void AutoReplacesTheLinesAndKeepsPointsArrowsAndAreasWhoseCornersStay()
        {
            var model = Build(LinedStreet, NarrowSide, Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90), Spline(100));
            var current = new OmsiMarkingSet();
            current.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = 1, Along = 12, Across = -1.5 });
            current.UnreadPointEntries.Add("p9 7 1 1");
            current.Lines.Add(new OmsiMarkingLine { From = "p0", To = "1.1.2", Style = OmsiMarkingStyle.LaneBoundary });
            current.Lines.Add(new OmsiMarkingLine { From = "0.0.2", To = "1.0.2", Style = OmsiMarkingStyle.LaneLine });
            current.Lines.Add(new OmsiMarkingLine { From = "0.0.1", To = "1.0.1", Style = OmsiMarkingStyle.EdgeLine });
            var kept = new OmsiMarkingArea { Fill = OmsiMarkingFill.Hatched };
            kept.Corners.AddRange(new[] { "1.1.2", "1.0.2", "p0" });
            current.Areas.Add(kept);
            // A corner where two lines crossed that are replaced: it goes.
            var gone = new OmsiMarkingArea { Fill = OmsiMarkingFill.Hatched };
            gone.Corners.AddRange(new[] { "1.1.2", "1.0.2", "x0.0.2~1.0.2~0.1.0~1.1.4~0" });
            current.Areas.Add(gone);
            current.Arrows.Add(new OmsiMarkingArrow { From = "1.1.2", To = "1.1.3", Kind = OmsiMarkingArrowKind.Straight });
            var before = string.Join("\n", current.WriteLines(OmsiMarkingPrefixes.Piece));

            var suggestion = OmsiRoadPieceMarkings.Suggest(model, current, new OmsiPieceMarkingOptions { GiveWay = OmsiGiveWayMarking.Both });
            Assert.AreEqual(before, string.Join("\n", current.WriteLines(OmsiMarkingPrefixes.Piece)), "the current set is not changed");
            Assert.AreEqual(3, suggestion.ReplacedLines);
            Assert.AreEqual(1, suggestion.RemovedAreas);
            var set = suggestion.Markings;
            CollectionAssert.AreEqual(new[] { OmsiMarkingStyle.GiveWayLine, OmsiMarkingStyle.SharkTeeth, OmsiMarkingStyle.BrokenEdgeLine }, set.Lines.Select(line => line.Style));
            Assert.IsFalse(set.Lines.Any(line => line.From == "p0" || line.To == "p0"), "the line at the point went with the lines replaced");
            Assert.AreEqual("p0", set.Points.Single().Key);
            CollectionAssert.AreEqual(new[] { "p9 7 1 1" }, set.UnreadPointEntries);
            CollectionAssert.AreEqual(kept.Corners, set.Areas.Single().Corners);
            Assert.AreEqual("1.1.2", set.Arrows.Single().From);
            Assert.Throws<ArgumentNullException>(() => OmsiRoadPieceMarkings.Suggest(null, current));
        }

        // ---- What the panel starts with ----

        [Test]
        public void ARedCycleCrossingSetEarlierPresetsTheSwitchSoAutoKeepsIt()
        {
            var definition = Piece(10, 90, 40, OmsiRoadPieceSide.Right, 90);
            var model = Build(CycleStreet, NarrowSide, definition, Spline(100));
            var red = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { RedCycleCrossing = true });
            var white = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions());

            Assert.IsTrue(OmsiRoadPieceMarkings.DefaultOptions(model, red.Markings).RedCycleCrossing);
            Assert.IsFalse(OmsiRoadPieceMarkings.DefaultOptions(model, white.Markings).RedCycleCrossing);
            Assert.IsFalse(OmsiRoadPieceMarkings.DefaultOptions(model, null).RedCycleCrossing);

            // Auto with the preset switch leaves the red area as it is, and one that lies elsewhere does not turn the switch on.
            var again = OmsiRoadPieceMarkings.Suggest(model, red.Markings, OmsiRoadPieceMarkings.DefaultOptions(model, red.Markings));
            Assert.AreEqual(1, again.Markings.Areas.Count(area => area.Fill == OmsiMarkingFill.Red));
            Assert.AreEqual(0, again.RemovedAreas);
            var elsewhere = white.Markings.Copy();
            var patch = new OmsiMarkingArea { Fill = OmsiMarkingFill.Red };
            patch.Corners.AddRange(new[] { "0.0.1", "0.0.2", "1.0.2" });
            elsewhere.Areas.Add(patch);
            Assert.IsFalse(OmsiRoadPieceMarkings.DefaultOptions(model, elsewhere).RedCycleCrossing);
        }

        [Test]
        public void TheEdgeLineSwitchStartsFromTheStoredChoiceAndNeverIsUnset()
        {
            var lined = Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90);
            var model = Build(LinedStreet, NarrowSide, lined, Spline(100));
            Assert.IsTrue(OmsiRoadPieceMarkings.HasProfileEdgeLine(model));

            // Never marked: cut where the profile has an edge line of its own.
            var fresh = OmsiRoadPieceMarkings.DefaultOptions(model, null);
            Assert.IsTrue(fresh.CutEdgeLine.HasValue);
            Assert.IsTrue(fresh.CutEdgeLine.Value);
            Assert.IsTrue(OmsiRoadPieceMarkings.DefaultOptions(model, new OmsiMarkingSet()).CutEdgeLine.Value);

            // Marked with the line kept: it stays kept.
            var kept = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { CutEdgeLine = false });
            var keptModel = BuildWith(LinedStreet, NarrowSide, lined, Spline(100), kept);
            var keptOptions = OmsiRoadPieceMarkings.DefaultOptions(keptModel, kept.Markings);
            Assert.IsTrue(keptOptions.CutEdgeLine.HasValue);
            Assert.IsFalse(keptOptions.CutEdgeLine.Value);

            // Marked with the line cut: it stays cut, with or without lines left.
            var cut = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { CutEdgeLine = true });
            var cutModel = BuildWith(LinedStreet, NarrowSide, lined, Spline(100), cut);
            Assert.IsTrue(OmsiRoadPieceMarkings.DefaultOptions(cutModel, cut.Markings).CutEdgeLine.Value);
            Assert.IsTrue(OmsiRoadPieceMarkings.DefaultOptions(cutModel, null).CutEdgeLine.Value);

            // The option the panel hands back is what the build uses: a kept line stays kept through Auto.
            var again = OmsiRoadPieceMarkings.Suggest(keptModel, kept.Markings, keptOptions);
            Assert.IsFalse(again.CutEdgeLine);
            Assert.IsEmpty(Lines(again, OmsiMarkingStyle.BrokenEdgeLine));
        }

        [Test]
        public void ALineDrawnByHandAtAPieceNeverMarkedLeavesTheEdgeLineSwitchWhereItStarted()
        {
            var lined = Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90);
            var model = Build(LinedStreet, NarrowSide, lined, Spline(100));
            var fresh = OmsiRoadPieceMarkings.DefaultOptions(model, null);
            Assert.AreEqual(true, fresh.CutEdgeLine);

            // A line set by hand writes no edge line choice, so the piece read again starts the switch as it did before the line.
            var anchors = new List<OmsiMarkingAnchor>(OmsiRoadPieceMarkingFrame.Of(model).ArmAnchors);
            var byHand = new OmsiMarkingSet();
            byHand.Lines.Add(new OmsiMarkingLine { From = anchors[0].Key, To = anchors[1].Key, Style = OmsiMarkingStyle.LaneLine });
            var again = OmsiRoadPieceDefinition.Parse(lined.Write());
            again.SetMarkings(byHand);
            Assert.IsNull(again.Mouths[0].CutsEdgeLine);
            var reloaded = Build(LinedStreet, NarrowSide, OmsiRoadPieceDefinition.Parse(again.Write()), Spline(100));
            Assert.IsNull(reloaded.Mouth.CutsEdgeLine);
            Assert.AreEqual(true, OmsiRoadPieceMarkings.DefaultOptions(reloaded, byHand).CutEdgeLine);
        }

        [Test]
        public void TheSharedFrameOfAPieceIsMadeOnceAndServesTheSuggestionAndThePreset()
        {
            var model = Build(LinedStreet, NarrowSide, Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90), Spline(100));
            var first = OmsiRoadPieceMarkingFrame.Shared(model);
            Assert.IsNotNull(first);
            Assert.AreSame(first, OmsiRoadPieceMarkingFrame.Shared(model));
            Assert.AreNotSame(first, OmsiRoadPieceMarkingFrame.Of(model), "Of lays out a frame anew");

            OmsiRoadPieceMarkings.DefaultOptions(model, null);
            OmsiRoadPieceMarkings.Suggest(model, null);
            Assert.AreSame(first, OmsiRoadPieceMarkingFrame.Shared(model), "neither made another frame");
            Assert.IsNull(OmsiRoadPieceMarkingFrame.Shared(null));
        }

        [Test]
        public void AKeptEdgeLineStaysKeptWhenEveryLineIsDeletedAfterwards()
        {
            var lined = Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90);
            var model = Build(LinedStreet, NarrowSide, lined, Spline(100));
            var kept = OmsiRoadPieceMarkings.Suggest(model, null, new OmsiPieceMarkingOptions { CutEdgeLine = false });
            var keptModel = BuildWith(LinedStreet, NarrowSide, lined, Spline(100), kept);
            Assert.AreEqual(false, keptModel.Mouth.CutsEdgeLine);
            var noLines = kept.Markings.Copy();
            noLines.Lines.Clear();
            Assert.AreEqual(false, OmsiRoadPieceMarkings.DefaultOptions(keptModel, noLines).CutEdgeLine, "kept on purpose, not read as never chosen");
            Assert.AreEqual(false, OmsiRoadPieceMarkings.DefaultOptions(keptModel, null).CutEdgeLine);
        }

        [Test]
        public void AProfileWithoutAnEdgeLineOfItsOwnStartsWithTheEdgeLineKept()
        {
            var model = Build(Street, NarrowSide, Piece(10, 90, 40, OmsiRoadPieceSide.Right, 90), Spline(100));
            Assert.IsFalse(OmsiRoadPieceMarkings.HasProfileEdgeLine(model));
            var options = OmsiRoadPieceMarkings.DefaultOptions(model, null, OmsiGiveWayMarking.Both);
            Assert.AreEqual(OmsiGiveWayMarking.Both, options.GiveWay);
            Assert.IsTrue(options.CutEdgeLine.HasValue);
            Assert.IsFalse(options.CutEdgeLine.Value);
        }

        [Test]
        public void AutoNeedsABuiltPiece()
        {
            var model = OmsiRoadPieceGenerator.Build(Piece(10, 90, 40, OmsiRoadPieceSide.Right, 90), Sli(Street), Sli(NarrowSide), Spline(100));
            model.Errors.Add("broken");
            Assert.Throws<ArgumentException>(() => OmsiRoadPieceMarkings.Suggest(model, null));
            Assert.Throws<ArgumentException>(() => OmsiRoadPieceMarkings.DefaultOptions(model, null));
            Assert.Throws<ArgumentNullException>(() => OmsiRoadPieceMarkings.DefaultOptions(null, null));
        }
    }
}
