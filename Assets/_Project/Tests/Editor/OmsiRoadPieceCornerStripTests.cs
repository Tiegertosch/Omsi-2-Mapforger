using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// Layers round a corner of a road piece (ADR 106, M1 step 5) strip by strip: each strip of the main road's layer turns into the
    /// side road's strip with the same place in the order outwards and meets it at the arm's start in place, height, texture and u; the
    /// outer edge runs on into the arm without a notch.
    /// </summary>
    public sealed partial class OmsiRoadPieceGeneratorTests
    {
        private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        /// <summary>A foreign .sli: textures, and strips as (texture, x/height pairs); pedestrians on both sidewalks, cars both ways.</summary>
        private static byte[] ForeignStreet(string[] textures, double halfRoad, IEnumerable<KeyValuePair<int, double[]>> strips, double sidewalkMiddle)
        {
            var text = new StringBuilder();
            foreach (var texture in textures)
                text.Append("[texture]\r\n").Append(texture).Append("\r\n\r\n");
            foreach (var strip in strips)
            {
                text.Append("[profile]\r\n").Append(strip.Key).Append("\r\n\r\n");
                for (var index = 0; index + 2 < strip.Value.Length; index += 3)
                    text.Append("[profilepnt]\r\n").Append(Number(strip.Value[index])).Append("\r\n").Append(Number(strip.Value[index + 1])).Append("\r\n")
                        .Append(Number(strip.Value[index + 2])).Append("\r\n0.2\r\n\r\n");
            }
            foreach (var path in new[]
                     {
                         new[] { 0, -halfRoad / 2, 0.1, 3.0, 1 }, new[] { 0, halfRoad / 2, 0.1, 3.0, 0 }, new[] { 1, -sidewalkMiddle, 0.25, 1.5, 2 },
                         new[] { 1, sidewalkMiddle, 0.25, 1.5, 2 }
                     })
                text.Append("[path]\r\n").Append((int)path[0]).Append("\r\n").Append(Number(path[1])).Append("\r\n").Append(Number(path[2])).Append("\r\n")
                    .Append(Number(path[3])).Append("\r\n").Append((int)path[4]).Append("\r\n\r\n");
            return Encoded(text.ToString());
        }

        private static KeyValuePair<int, double[]> ProfileStrip(int texture, params double[] points) => new KeyValuePair<int, double[]>(texture, points);

        /// <summary>
        /// A street whose sidewalks have two strips: slabs outside (texture 2) and a granite band at the kerb (texture 1), the kerb's face
        /// in texture 1; <paramref name="outerSlabs"/> false leaves the slabs out, <paramref name="slabs"/> names their texture.
        /// </summary>
        private static byte[] TwoStripStreet(double halfRoad, double granite, double slabWidth, bool outerSlabs = true, string slabs = "str_slabs.bmp")
        {
            var strips = new List<KeyValuePair<int, double[]>>();
            foreach (var sign in new[] { -1.0, 1.0 })
            {
                var kerb = sign * halfRoad;
                var band = sign * (halfRoad + granite);
                var outer = sign * (halfRoad + granite + slabWidth);
                // Points listed left to right, u growing outwards on both sides.
                if (sign < 0)
                {
                    if (outerSlabs)
                        strips.Add(ProfileStrip(2, outer, 0.25, 0.9, band, 0.25, 0.1));
                    strips.Add(ProfileStrip(1, band, 0.25, 0.4, kerb, 0.25, 0.1, kerb, 0.1, 0.0));
                }
                else
                {
                    strips.Add(ProfileStrip(1, kerb, 0.1, 0.0, kerb, 0.25, 0.1, band, 0.25, 0.4));
                    if (outerSlabs)
                        strips.Add(ProfileStrip(2, band, 0.25, 0.1, outer, 0.25, 0.9));
                }
            }
            strips.Add(ProfileStrip(0, -halfRoad, 0.1, 0.0, halfRoad, 0.1, 1.0));
            return ForeignStreet(new[] { "str_asphdrk.bmp", "str_granite.bmp", slabs }, halfRoad, strips, halfRoad + granite + slabWidth / 2);
        }

        private static IEnumerable<Case> CornerCases()
        {
            foreach (var side in new[] { OmsiRoadPieceSide.Right, OmsiRoadPieceSide.Left })
                foreach (var angle in new[] { 50.0, 75.0, 90.0, 120.0 })
                    yield return Make(OmsiRoadPieceLayoutTests.Street, OmsiRoadPieceLayoutTests.WideSide, OmsiRoadPieceLayoutTests.Piece(0, 160, 60, side, angle),
                        Chained(OmsiRoadPieceLayoutTests.Spline(200), 12.75));
            // In a curve with gradient and cant.
            yield return Make(OmsiRoadPieceLayoutTests.Street, OmsiRoadPieceLayoutTests.WideSide, OmsiRoadPieceLayoutTests.Piece(20, 100, 60, OmsiRoadPieceSide.Right, 75),
                Chained(OmsiRoadPieceLayoutTests.Spline(120, 150, 3, 5, 2.5, 1.5), 5.5));
            foreach (var side in new[] { OmsiRoadPieceSide.Right, OmsiRoadPieceSide.Left })
                yield return MakeRaw(TwoStripStreet(5.5, 1.5, 3.5), TwoStripStreet(4.0, 1.0, 2.0), OmsiRoadPieceLayoutTests.Piece(0, 60, 30, side, 75),
                    Chained(OmsiRoadPieceLayoutTests.Spline(60), 3.2));
        }

        private static string Name(Case piece)
        {
            var mouth = piece.Definition.Mouths[0];
            return (piece.Main ?? "two-strip street") + " " + mouth.Side + " " + Number(mouth.AngleDegrees) + "°";
        }

        /// <summary>A vertex of the model in piece-local coordinates with its distance along the arm and its t across the side road.</summary>
        private struct ArmVertex
        {
            public double X, Y, H, U, Distance, T;
            public string Texture;
        }

        /// <summary>The side road's layers as the generator classifies them.</summary>
        private static OmsiCrossSectionLayers SideLayers(Case piece)
        {
            var mouth = piece.Definition.Mouths[0];
            return OmsiCrossSectionLayers.Classify(piece.SideProfile, OmsiRoadTypeStore.Read(piece.SideBytes ?? Sli(piece.Side)), mouth.Mirrored, piece.Definition.SideKinds);
        }

        /// <summary>The vertices of the model's surfaces lying flat (faces such as a kerb's are left out).</summary>
        private static List<ArmVertex> ArmVertices(OmsiRoadPieceModel model)
        {
            var arm = model.Layout.Arm;
            var result = new List<ArmVertex>();
            foreach (var mesh in model.Meshes)
            {
                var flat = new HashSet<int>();
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                {
                    double[] P(int vertex) => new[] { mesh.Positions[vertex * 3], mesh.Positions[vertex * 3 + 1], mesh.Positions[vertex * 3 + 2] };
                    var a = P(mesh.Triangles[index]);
                    var b = P(mesh.Triangles[index + 1]);
                    var c = P(mesh.Triangles[index + 2]);
                    double ux = b[0] - a[0], uy = b[1] - a[1], uz = b[2] - a[2], vx = c[0] - a[0], vy = c[1] - a[1], vz = c[2] - a[2];
                    double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                    if (Math.Abs(ny) > 0.5 * Math.Sqrt(nx * nx + ny * ny + nz * nz))
                        for (var k = 0; k < 3; k++)
                            flat.Add(mesh.Triangles[index + k]);
                }
                foreach (var index in flat)
                {
                    double x = mesh.Positions[index * 3], y = mesh.Positions[index * 3 + 2];
                    result.Add(new ArmVertex
                    {
                        X = x, Y = y, H = mesh.Positions[index * 3 + 1], U = mesh.Uvs[index * 2], Texture = mesh.Texture,
                        Distance = x * arm.DirectionX + y * arm.DirectionY, T = x * arm.DirectionY - y * arm.DirectionX
                    });
                }
            }
            return result;
        }

        /// <summary>Whether a vertex on the arm's start lies on a part (flat or upright) of the side profile with its texture, u and height.</summary>
        private static bool OnSideProfile(Case piece, ArmVertex vertex)
        {
            var layout = piece.Model.Layout;
            var profile = piece.SideProfile;
            foreach (var strip in profile.Strips)
            {
                if (System.IO.Path.GetFileName(profile.Textures[strip.TextureIndex].Path) != vertex.Texture)
                    continue;
                for (var index = 0; index + 1 < strip.Points.Count; index++)
                {
                    var a = strip.Points[index];
                    var b = strip.Points[index + 1];
                    double share;
                    if (Math.Abs(b.X - a.X) >= OmsiSplineSurface.MinimumWidth)
                    {
                        share = (vertex.T - a.X) / (b.X - a.X);
                        if (share < -1e-6 || share > 1.0 + 1e-6)
                            continue;
                    }
                    else
                    {
                        if (Math.Abs(vertex.T - a.X) > Tolerance || Math.Abs(b.Height - a.Height) < 1e-9)
                            continue;
                        // An upright part: where the vertex lies between bottom and top, by its height over the side road there.
                        var bottom = layout.HeightAt(vertex.X, vertex.Y, layout.BaseHeight + a.Height - layout.SideRoadHeight, a.Height);
                        var top = layout.HeightAt(vertex.X, vertex.Y, layout.BaseHeight + b.Height - layout.SideRoadHeight, b.Height);
                        share = (vertex.H - bottom) / (top - bottom);
                        if (share < -1e-3 || share > 1.0 + 1e-3)
                            continue;
                    }
                    var height = a.Height + (b.Height - a.Height) * share;
                    var expected = layout.HeightAt(vertex.X, vertex.Y, layout.BaseHeight + height - layout.SideRoadHeight, height);
                    if (Math.Abs(expected - vertex.H) < Tolerance && Math.Abs(a.U + (b.U - a.U) * share - vertex.U) < Tolerance)
                        return true;
                }
            }
            return false;
        }

        [Test]
        public void LayersRoundACornerMeetTheSideRoadsStripsAtTheArmsStart()
        {
            foreach (var piece in CornerCases())
            {
                var model = piece.Model;
                var arm = model.Layout.Arm;
                var sideLayers = SideLayers(piece);
                var onStart = ArmVertices(model).Where(vertex => Math.Abs(vertex.Distance - arm.Start) < 1e-4).ToList();
                var corners = model.Layout.Shapes.Where(shape => shape.Part == OmsiRoadPieceShapePart.RoundCorner && !shape.IsLine).ToList();
                Assert.AreEqual(2, corners.Count, Name(piece) + ": the sidewalks follow both corners");
                foreach (var shape in corners)
                {
                    var partner = sideLayers.ByIndex(shape.PartnerLayerIndex);
                    Assert.IsNotNull(partner, Name(piece) + ": the corner names its partner");
                    // Every vertex on the arm's start where the partner lies is on the side profile: texture, u and height.
                    // (The mouth's surface ends on the partner's inner edge too, in the carriageway's texture.)
                    var textures = partner.Strips.Select(strip => System.IO.Path.GetFileName(piece.SideProfile.Textures[piece.SideProfile.Strips[strip].TextureIndex].Path)).ToList();
                    var inside = onStart.Where(vertex => vertex.T > partner.Left - Tolerance && vertex.T < partner.Right + Tolerance && textures.Contains(vertex.Texture)).ToList();
                    Assert.IsNotEmpty(inside);
                    foreach (var vertex in inside)
                        Assert.IsTrue(OnSideProfile(piece, vertex), Name(piece) + string.Format(CultureInfo.InvariantCulture,
                            ": a vertex at the arm's start off the side profile: t {0:0.###}, h {1:0.###}, u {2:0.###}, {3}", vertex.T, vertex.H, vertex.U, vertex.Texture));
                    // And the corner ends exactly on each end of each flat part of the partner's strips: one more vertex there than the arm's own.
                    var profile = piece.SideProfile;
                    foreach (var strip in profile.Strips)
                    {
                        var texture = System.IO.Path.GetFileName(profile.Textures[strip.TextureIndex].Path);
                        for (var index = 0; index + 1 < strip.Points.Count; index++)
                        {
                            var a = strip.Points[index];
                            var b = strip.Points[index + 1];
                            if (Math.Abs(b.X - a.X) < OmsiSplineSurface.MinimumWidth || Math.Min(a.X, b.X) < partner.Left - 1e-6 || Math.Max(a.X, b.X) > partner.Right + 1e-6)
                                continue;
                            foreach (var end in new[] { a, b })
                            {
                                bool Same(ArmVertex vertex) => vertex.Texture == texture && Math.Abs(vertex.T - end.X) < Tolerance && Math.Abs(vertex.U - end.U) < Tolerance &&
                                                              Math.Abs(vertex.H - model.Layout.HeightAt(vertex.X, vertex.Y,
                                                                  model.Layout.BaseHeight + end.Height - model.Layout.SideRoadHeight, end.Height)) < Tolerance;
                                // The arm's own strips put one vertex there for each flat strip part ending there in this texture, u and height.
                                var own = profile.Strips.Where(other => System.IO.Path.GetFileName(profile.Textures[other.TextureIndex].Path) == texture)
                                    .Sum(other => Enumerable.Range(0, other.Points.Count - 1).Count(k =>
                                        Math.Abs(other.Points[k + 1].X - other.Points[k].X) >= OmsiSplineSurface.MinimumWidth &&
                                        new[] { other.Points[k], other.Points[k + 1] }.Any(p => Math.Abs(p.X - end.X) < 1e-9 && Math.Abs(p.Height - end.Height) < 1e-9 &&
                                                                                                 Math.Abs(p.U - end.U) < 1e-9)));
                                Assert.Greater(onStart.Count(Same), own, Name(piece) + string.Format(CultureInfo.InvariantCulture,
                                    ": the corner does not end on the side strip's point t {0:0.###}, h {1:0.###}, u {2:0.###}, {3}", end.X, end.Height, end.U, texture));
                            }
                        }
                    }
                }
                Assert.IsFalse(model.Warnings.Any(warning => warning.Contains("the spline is cut at")), Name(piece) + ": " + string.Join(Environment.NewLine, model.Warnings));
            }
        }

        [Test]
        public void EachStripRoundACornerKeepsItsTextureAndURange()
        {
            foreach (var side in new[] { OmsiRoadPieceSide.Right, OmsiRoadPieceSide.Left })
            {
                var piece = MakeRaw(TwoStripStreet(5.5, 1.5, 3.5), TwoStripStreet(4.0, 1.0, 2.0), OmsiRoadPieceLayoutTests.Piece(0, 60, 30, side, 75),
                    Chained(OmsiRoadPieceLayoutTests.Spline(60), 3.2));
                Assert.IsFalse(piece.Model.Warnings.Any(warning => warning.Contains("strip part") || warning.Contains("another texture")),
                    string.Join(Environment.NewLine, piece.Model.Warnings));
                var corners = piece.Model.Layout.Shapes.Where(shape => shape.Part == OmsiRoadPieceShapePart.RoundCorner && !shape.IsLine).ToList();
                // u of the slabs runs 0.1 to 0.9 in both profiles, of the granite band 0.1 to 0.4 (its kerb face 0 to 0.1).
                var ranges = new Dictionary<string, double[]> { { "str_slabs.bmp", new[] { 0.1, 0.9 } }, { "str_granite.bmp", new[] { 0.0, 0.4 } } };
                var seen = new HashSet<string>();
                foreach (var mesh in piece.Model.Meshes)
                    for (var index = 0; index < mesh.Triangles.Count; index += 3)
                    {
                        var corner = Enumerable.Range(0, 3).Select(k => mesh.Triangles[index + k]).ToList();
                        double cx = corner.Average(v => mesh.Positions[v * 3]), cy = corner.Average(v => mesh.Positions[v * 3 + 2]);
                        if (!corners.Any(shape => Inside(shape.Points, cx, cy) && Distance(shape.Points, cx, cy) > 0.02))
                            continue;
                        if (!ranges.TryGetValue(mesh.Texture, out var range))
                        {
                            Assert.Fail("A corner triangle in " + mesh.Texture);
                            continue;
                        }
                        seen.Add(mesh.Texture);
                        foreach (var vertex in corner)
                            Assert.That(mesh.Uvs[vertex * 2], Is.InRange(range[0] - Tolerance, range[1] + Tolerance), mesh.Texture + " " + side);
                    }
                CollectionAssert.AreEquivalent(ranges.Keys, seen, side + ": both strips are laid out round the corners");
            }
        }

        [Test]
        public void StripsThatDoNotPairUpAreSpreadOverTheSideLayerWithAWarning()
        {
            // The side road's sidewalks have the granite band only.
            var piece = MakeRaw(TwoStripStreet(5.5, 1.5, 3.5), TwoStripStreet(4.0, 2.5, 0.0, false), OmsiRoadPieceLayoutTests.Piece(0, 60, 30, OmsiRoadPieceSide.Right, 75),
                Chained(OmsiRoadPieceLayoutTests.Spline(60), 3.2));
            Assert.AreEqual(2, piece.Model.Warnings.Count(warning => warning.Contains("strip part(s)")), string.Join(Environment.NewLine, piece.Model.Warnings));
            // Another texture for the outer strip on the side road.
            var other = MakeRaw(TwoStripStreet(5.5, 1.5, 3.5), TwoStripStreet(4.0, 1.0, 2.0, true, "str_other.bmp"),
                OmsiRoadPieceLayoutTests.Piece(0, 60, 30, OmsiRoadPieceSide.Right, 75), Chained(OmsiRoadPieceLayoutTests.Spline(60), 3.2));
            Assert.AreEqual(2, other.Model.Warnings.Count(warning => warning.Contains("another texture")), string.Join(Environment.NewLine, other.Model.Warnings));
            // Either way the outer edge still ends on the side layer's outer edge at the arm's start.
            foreach (var model in new[] { piece.Model, other.Model })
            {
                var arm = model.Layout.Arm;
                var outermost = ArmVertices(model).Where(vertex => Math.Abs(vertex.Distance - arm.Start) < 1e-4).Max(vertex => Math.Abs(vertex.T));
                Assert.AreEqual(model == piece.Model ? 6.5 : 7.0, outermost, Tolerance);
            }
        }

        [Test]
        public void TheOuterEdgeRunsOnIntoTheArmWithoutANotch()
        {
            foreach (var piece in CornerCases())
            {
                var layout = piece.Model.Layout;
                var arm = layout.Arm;
                var sideLayers = SideLayers(piece);
                var mainLayers = OmsiCrossSectionLayers.Classify(piece.MainProfile, OmsiRoadTypeStore.Read(piece.MainBytes ?? Sli(piece.Main)), piece.Spline.IsMirrored,
                    piece.Definition.MainKinds);
                var sigma = piece.Definition.Mouths[0].Side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
                foreach (var shape in layout.Shapes.Where(shape => shape.Part == OmsiRoadPieceShapePart.RoundCorner && !shape.IsLine))
                {
                    var layer = mainLayers.ByIndex(shape.LayerIndex);
                    var partner = sideLayers.ByIndex(shape.PartnerLayerIndex);
                    var up = shape.Upstream.Value;
                    var mainOuter = sigma > 0 ? layer.Right : layer.Left;
                    var sideOuter = up == sigma > 0 ? partner.Right : partner.Left;
                    var line = shape.Parallel(mainOuter, sideOuter, layer.Height, partner.Height).Points;
                    var name = Name(piece) + (up ? " upstream" : " downstream");
                    // It ends on the arm's outer edge at the arm's start.
                    var end = line[line.Count - 1];
                    Assert.AreEqual(arm.Start, end.X * arm.DirectionX + end.Y * arm.DirectionY, 1e-6, name);
                    Assert.AreEqual(sideOuter, end.X * arm.DirectionY - end.Y * arm.DirectionX, 1e-6, name);
                    // The edge with the arm's edge after it turns one way only (the corner's way), and at the arm's start by less than 3°.
                    var points = line.Select(point => new[] { point.X, point.Y }).ToList();
                    points.Add(new[] { end.X + arm.DirectionX * 2.0, end.Y + arm.DirectionY * 2.0 });
                    var headings = new List<double>();
                    for (var index = 0; index + 1 < points.Count; index++)
                    {
                        double dx = points[index + 1][0] - points[index][0], dy = points[index + 1][1] - points[index][1];
                        if (Math.Sqrt(dx * dx + dy * dy) > 0.02)
                            headings.Add(Math.Atan2(dy, dx));
                    }
                    var turns = Enumerable.Range(0, headings.Count - 1).Select(k => Math.IEEERemainder(headings[k + 1] - headings[k], 2.0 * Math.PI) * 180.0 / Math.PI).ToList();
                    var total = turns.Sum();
                    Assert.Less(Math.Abs(turns[turns.Count - 1]), 3.0, name + ": the edge meets the arm's edge at an angle");
                    foreach (var turn in turns)
                        Assert.Greater(turn * Math.Sign(total), -1.0, name + ": the outer edge turns back (a notch) by " + Number(turn) + "°");
                }
            }
        }
    }
}
