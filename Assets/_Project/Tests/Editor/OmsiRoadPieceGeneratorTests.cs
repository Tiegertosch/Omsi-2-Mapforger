using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// The object of a road piece with one mouth (ADR 106, M1 step 5): its model joins the main spline exactly at both cuts and the
    /// side spline at the port, its surfaces are sound and face up, the mouth leaves room for layers crossing it, and its .sco carries
    /// the definition and connection points with real heights.
    /// </summary>
    public sealed partial class OmsiRoadPieceGeneratorTests
    {
        private const string MainPath = @"Splines\Test\Main.sli";
        private const string SidePath = @"Splines\Test\Side.sli";
        private const double Tolerance = 1e-3;

        private static byte[] Sli(string description)
        {
            return OmsiTextFile.Encode(OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(description)).Sli, OmsiTextEncoding.Windows1252);
        }

        private sealed class Case
        {
            public OmsiRoadPieceDefinition Definition;
            public string Main, Side;
            public byte[] MainBytes, SideBytes;
            public OmsiSplineRecord Spline, SideSpline;
            public OmsiRoadPieceModel Model;
            public OmsiSplineProfile MainProfile => OmsiSplineProfile.Parse(MainBytes ?? Sli(Main), MainPath);
            public OmsiSplineProfile SideProfile => OmsiSplineProfile.Parse(SideBytes ?? Sli(Side), SidePath);
        }

        private static Case Make(string main, string side, OmsiRoadPieceDefinition definition, OmsiSplineRecord spline, OmsiSplineRecord sideSpline = null)
        {
            var model = OmsiRoadPieceGenerator.Build(definition, Sli(main), Sli(side), spline, sideSpline, "Test piece");
            Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
            return new Case { Definition = definition, Main = main, Side = side, Spline = spline, SideSpline = sideSpline, Model = model };
        }

        private static OmsiSplineRecord Chained(OmsiSplineRecord spline, double chain)
        {
            spline.ChainOffset = chain;
            return spline;
        }

        private static Case A1(OmsiRoadPieceSide side = OmsiRoadPieceSide.Right)
        {
            return Make(OmsiRoadPieceLayoutTests.A1Main, OmsiRoadPieceLayoutTests.NarrowSide, OmsiRoadPieceLayoutTests.Piece(10, 90, 40, side, 60),
                Chained(OmsiRoadPieceLayoutTests.Spline(100), 37.3));
        }

        private static Case A2()
        {
            return Make(OmsiRoadPieceLayoutTests.Street, OmsiRoadPieceLayoutTests.WideSide, OmsiRoadPieceLayoutTests.Piece(0, 160, 60, OmsiRoadPieceSide.Right, 35),
                Chained(OmsiRoadPieceLayoutTests.Spline(200), 12.75));
        }

        private static Case A3(OmsiRoadPieceSide side)
        {
            var spline = Chained(OmsiRoadPieceLayoutTests.Spline(120, 150, 3, 5, 2.5, 1.5), 5.5);
            var main = OmsiRoadPieceLayoutTests.Layers(OmsiRoadPieceLayoutTests.Street);
            var definition = OmsiRoadPieceLayoutTests.Piece(20, 80, 30, side, 80);
            var mouthSide = side == OmsiRoadPieceSide.Right ? main.RightSide : main.LeftSide;
            var sidewalk = mouthSide.Single(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            definition.Mouths[0].UpstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross);
            definition.Mouths[0].DownstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross);
            return Make(OmsiRoadPieceLayoutTests.Street, OmsiRoadPieceLayoutTests.SharedSurface, definition, spline);
        }

        private static IEnumerable<Case> Cases()
        {
            yield return A1();
            yield return A1(OmsiRoadPieceSide.Left);
            yield return A2();
            yield return A3(OmsiRoadPieceSide.Right);
            yield return A3(OmsiRoadPieceSide.Left);
        }

        /// <summary>A vertex of the model in the main spline's tile: x, y plan, h absolute height, u, v and its texture file.</summary>
        private struct Vertex
        {
            public double X, Y, H, U, V;
            public string Texture;
        }

        private static List<Vertex> ModelVertices(OmsiRoadPieceModel model)
        {
            var frame = model.Layout.Frame;
            var result = new List<Vertex>();
            foreach (var mesh in model.Meshes)
                for (var index = 0; index < mesh.Positions.Count / 3; index++)
                {
                    frame.ToTile(mesh.Positions[index * 3], mesh.Positions[index * 3 + 2], out var x, out var y);
                    result.Add(new Vertex
                    {
                        X = x, Y = y, H = mesh.Positions[index * 3 + 1] + frame.OriginHeight, U = mesh.Uvs[index * 2], V = mesh.Uvs[index * 2 + 1], Texture = mesh.Texture
                    });
                }
            return result;
        }

        private static List<Vertex> SplineVertices(OmsiSplineRecord spline, OmsiSplineProfile profile)
        {
            var result = new List<Vertex>();
            foreach (var surface in OmsiSplineSurface.Build(spline, profile, true))
            {
                var texture = System.IO.Path.GetFileName(profile.Textures[surface.TextureIndex].Path);
                for (var index = 0; index < surface.VertexCount; index++)
                    result.Add(new Vertex
                    {
                        X = surface.Positions[index * 3], Y = surface.Positions[index * 3 + 2], H = surface.Positions[index * 3 + 1], U = surface.Uvs[index * 2],
                        V = surface.Uvs[index * 2 + 1], Texture = texture
                    });
            }
            return result;
        }

        private static double Fraction(double value) => value - Math.Floor(value);

        private static bool SameV(double a, double b)
        {
            var difference = Math.Abs(Fraction(a) - Fraction(b));
            return difference < Tolerance || Math.Abs(difference - 1.0) < Tolerance;
        }

        /// <summary>Every vertex of <paramref name="expected"/> has a vertex of <paramref name="actual"/> in the same place, height, texture, u and v.</summary>
        private static void AssertCovered(List<Vertex> expected, List<Vertex> actual, string what)
        {
            Assert.IsNotEmpty(expected, what + ": no vertices to compare");
            foreach (var want in expected)
            {
                var found = actual.Any(have => have.Texture == want.Texture && Math.Abs(have.X - want.X) < Tolerance && Math.Abs(have.Y - want.Y) < Tolerance &&
                                               Math.Abs(have.H - want.H) < Tolerance && Math.Abs(have.U - want.U) < Tolerance && SameV(have.V, want.V));
                if (found)
                    continue;
                var near = actual.Where(have => have.Texture == want.Texture).DefaultIfEmpty(actual[0]).OrderBy(have => (have.X - want.X) * (have.X - want.X) + (have.Y - want.Y) * (have.Y - want.Y)).First();
                Assert.Fail(what + string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    ": no vertex at ({0:0.###}, {1:0.###}, h {2:0.###}, uv {3:0.###} {4:0.###}, {5}); nearest ({6:0.###}, {7:0.###}, h {8:0.###}, uv {9:0.###} {10:0.###}, {11})",
                    want.X, want.Y, want.H, want.U, want.V, want.Texture, near.X, near.Y, near.H, near.U, near.V, near.Texture));
            }
        }

        /// <summary>The vertices of a spline's surfaces on its cross-section at a distance (no skew in these cases).</summary>
        private static List<Vertex> AtDistance(List<Vertex> vertices, OmsiSplineRecord spline, double distance)
        {
            OmsiMapGeometry.GetLocalFrameAt(spline, distance, out var centre, out var heading);
            // Along the spline's direction there: (sin, cos) in tile coordinates.
            return vertices.Where(vertex => Math.Abs((vertex.X - centre.X) * Math.Sin(heading) + (vertex.Y - centre.Y) * Math.Cos(heading)) < 1e-6).ToList();
        }

        [Test]
        public void BothEndsMatchTheRestOfTheSplineInPlaceHeightAndTextureCoordinates()
        {
            foreach (var piece in Cases())
                AssertSeams(piece);
        }

        /// <summary>Both cuts of the piece match the rest of its main spline in place, height, texture, u and v, both ways round.</summary>
        private static void AssertSeams(Case piece)
        {
            {
                var definition = piece.Definition;
                var profile = piece.MainProfile;
                var model = ModelVertices(piece.Model);
                var name = (piece.Main ?? "raw profile") + " (" + definition.Mouths[0].Side + (piece.Spline.IsMirrored ? ", mirrored" : "") + ")";
                // The rest of the spline before and after the piece, as cutting it out leaves it; a piece from the spline's start compares with the whole.
                var before = definition.StartStation > 0 ? OmsiRoadPieceGenerator.Section(piece.Spline, 0.0, definition.StartStation) : piece.Spline;
                var beforeAt = definition.StartStation > 0 ? before.LengthMeters : 0.0;
                var after = definition.EndStation < piece.Spline.LengthMeters
                    ? OmsiRoadPieceGenerator.Section(piece.Spline, definition.EndStation, piece.Spline.LengthMeters) : piece.Spline;
                var afterAt = definition.EndStation < piece.Spline.LengthMeters ? 0.0 : piece.Spline.LengthMeters;
                AssertCovered(AtDistance(SplineVertices(before, profile), before, beforeAt), AtDistance(model, before, beforeAt), name + " at s0");
                AssertCovered(AtDistance(SplineVertices(after, profile), after, afterAt), AtDistance(model, after, afterAt), name + " at s1");
                // And the other way round: nothing of the piece on its end lines that the spline does not draw there.
                AssertCovered(AtDistance(model, before, beforeAt), AtDistance(SplineVertices(before, profile), before, beforeAt), name + ": piece at s0");
                AssertCovered(AtDistance(model, after, afterAt), AtDistance(SplineVertices(after, profile), after, afterAt), name + ": piece at s1");
            }
        }

        [Test]
        public void TheSectionDrawsWhatTheWholeSplineDrawsThere()
        {
            var spline = Chained(OmsiRoadPieceLayoutTests.Spline(120, 150, 3, 5, 2.5, 1.5), 5.5);
            spline.IsSplineH = false;
            var section = OmsiRoadPieceGenerator.Section(spline, 20, 80);
            foreach (var distance in new[] { 0.0, 13.7, 60.0 })
            {
                OmsiMapGeometry.GetLocalFrameAt(spline, 20 + distance, out var whole, out var wholeHeading);
                OmsiMapGeometry.GetLocalFrameAt(section, distance, out var part, out var partHeading);
                Assert.AreEqual(whole.X, part.X, 1e-6);
                Assert.AreEqual(whole.Y, part.Y, 1e-6);
                Assert.AreEqual(wholeHeading, partHeading, 1e-9);
                foreach (var across in new[] { -4.0, 0.0, 6.5, 12.0 })
                    Assert.AreEqual(spline.SurfaceHeightAt(20 + distance, across, 10), section.SurfaceHeightAt(distance, across, 10), 1e-9);
            }
            Assert.AreEqual(25.5, section.ChainOffset.Value, 1e-12);
        }

        [Test]
        public void ThePortMatchesTheStartOfTheSideSpline()
        {
            foreach (var withHeight in new[] { false, true })
            {
                var definition = OmsiRoadPieceLayoutTests.Piece(10, 90, 40, OmsiRoadPieceSide.Right, 60);
                var spline = Chained(OmsiRoadPieceLayoutTests.Spline(100, 0, 2, 2, 1, 1), 3);
                var side = new OmsiSplineRecord
                {
                    Height = 10.8 + (withHeight ? 0.9 : 0.0), EndHeight = 12, GradientStartPercent = 4, GradientEndPercent = 2, CantStartPercent = -1.5,
                    CantEndPercent = 0, LengthMeters = 60, ChainOffset = 0
                };
                var first = Make(OmsiRoadPieceLayoutTests.A1Main, OmsiRoadPieceLayoutTests.Street, definition, spline, side);
                var arm = first.Model.Layout.Arm;
                side.LocalX = arm.PortTileX;
                side.LocalY = arm.PortTileY;
                side.HeadingDegrees = arm.PortHeadingRadians * 180.0 / Math.PI;
                var piece = Make(OmsiRoadPieceLayoutTests.A1Main, OmsiRoadPieceLayoutTests.Street, definition, spline, side);
                Assert.AreEqual(arm.PortTileX, piece.Model.Layout.Arm.PortTileX, 1e-9);
                var expected = AtDistance(SplineVertices(side, piece.SideProfile), side, 0.0);
                var model = AtDistance(ModelVertices(piece.Model), side, 0.0);
                AssertCovered(expected, model, "port");
                // The connection point at the port lies on the side spline's start with its height and heading.
                var port = piece.Model.Connections[2];
                piece.Model.Layout.Frame.ToTile(port.X, port.Y, out var x, out var y);
                Assert.AreEqual(side.LocalX, x, 1e-6);
                Assert.AreEqual(side.LocalY, y, 1e-6);
                Assert.AreEqual(side.Height, port.Height + piece.Model.Layout.Frame.OriginHeight, 1e-6);
                var heading = piece.Model.Layout.Frame.OriginHeadingRadians * 180.0 / Math.PI + port.HeadingDegrees;
                Assert.AreEqual(0.0, Math.IEEERemainder(heading - side.HeadingDegrees, 360.0), 1e-6);
            }
        }

        [Test]
        public void TheModelParsesAndHasNoDegenerateOrDownwardTriangles()
        {
            foreach (var piece in Cases())
            {
                var model = piece.Model;
                var x = OmsiXMesh.Parse(Encoding.UTF8.GetBytes(model.Generated.Model));
                Assert.AreEqual(model.Meshes.Sum(mesh => mesh.Positions.Count / 3), x.Positions.Count);
                Assert.AreEqual(model.Meshes.Sum(mesh => mesh.Triangles.Count), x.TriangleIndices.Count);
                Assert.AreEqual(model.Meshes.Count, x.Materials.Count);
                foreach (var mesh in model.Meshes)
                    for (var index = 0; index < mesh.Triangles.Count; index += 3)
                    {
                        double[] P(int vertex) => new[] { mesh.Positions[vertex * 3], mesh.Positions[vertex * 3 + 1], mesh.Positions[vertex * 3 + 2] };
                        var a = P(mesh.Triangles[index]);
                        var b = P(mesh.Triangles[index + 1]);
                        var c = P(mesh.Triangles[index + 2]);
                        double ux = b[0] - a[0], uy = b[1] - a[1], uz = b[2] - a[2], vx = c[0] - a[0], vy = c[1] - a[1], vz = c[2] - a[2];
                        double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                        var area = 0.5 * Math.Sqrt(nx * nx + ny * ny + nz * nz);
                        Assert.Greater(area, 1e-6, piece.Main + " " + piece.Definition.Mouths[0].Side + " " + piece.Definition.Mouths[0].AngleDegrees + " " + mesh.Texture + ": degenerate triangle at " + string.Join(" / ", new[] { a, b, c }.Select(p => string.Join(" ", p.Select(q => q.ToString("0.####"))))));
                        // Faces lying flat face up (OMSI's normal (b - a) × (c - a)); upright faces may face either way.
                        var flat = Math.Abs(ny) / (2.0 * area);
                        if (flat > 0.5)
                            Assert.Greater(ny, 0.0, mesh.Texture + ": a flat face facing down");
                    }
            }
        }

        [Test]
        public void TheLaidOutSurfacesHaveNoEdgeLongerThanTwoMetres()
        {
            var piece = A3(OmsiRoadPieceSide.Right);
            var layout = piece.Model.Layout;
            var mouth = layout.MouthSurface.Points;
            double minX = mouth.Min(p => p.X), maxX = mouth.Max(p => p.X), minY = mouth.Min(p => p.Y), maxY = mouth.Max(p => p.Y);
            var checkedTriangles = 0;
            foreach (var mesh in piece.Model.Meshes)
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                {
                    var corners = Enumerable.Range(0, 3).Select(k => mesh.Triangles[index + k]).Select(v => new[] { mesh.Positions[v * 3], mesh.Positions[v * 3 + 2] }).ToList();
                    var cx = corners.Average(p => p[0]);
                    var cy = corners.Average(p => p[1]);
                    if (!Inside(mouth, cx, cy))
                        continue;
                    checkedTriangles++;
                    for (var k = 0; k < 3; k++)
                    {
                        var a = corners[k];
                        var b = corners[(k + 1) % 3];
                        Assert.LessOrEqual(Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1])), OmsiRoadPieceGenerator.MaximumEdge + 1e-6);
                    }
                }
            Assert.Greater(checkedTriangles, 10);
            Assert.Less(minX, maxX);
            Assert.Less(minY, maxY);
        }

        private static bool Inside(List<OmsiPiecePoint> ring, double x, double y)
        {
            var inside = false;
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
                if ((ring[i].Y > y) != (ring[j].Y > y) && x < (ring[j].X - ring[i].X) * (y - ring[i].Y) / (ring[j].Y - ring[i].Y) + ring[i].X)
                    inside = !inside;
            return inside;
        }

        private static double Distance(List<OmsiPiecePoint> ring, double x, double y)
        {
            var best = double.MaxValue;
            for (var index = 0; index < ring.Count; index++)
            {
                var a = ring[index];
                var b = ring[(index + 1) % ring.Count];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                var square = dx * dx + dy * dy;
                var share = square < 1e-12 ? 0.0 : Math.Max(0.0, Math.Min(1.0, ((x - a.X) * dx + (y - a.Y) * dy) / square));
                best = Math.Min(best, Math.Sqrt(Math.Pow(a.X + dx * share - x, 2) + Math.Pow(a.Y + dy * share - y, 2)));
            }
            return best;
        }

        [Test]
        public void TheMouthLeavesRoomForTheCyclePathCrossingIt()
        {
            foreach (var setback in new[] { 0.0, 1.5 })
            {
                var definition = OmsiRoadPieceLayoutTests.Piece(10, 90, 40, OmsiRoadPieceSide.Right, 60);
                var layers = OmsiRoadPieceLayoutTests.Layers(OmsiRoadPieceLayoutTests.A1Main);
                var cycle = layers.RightSide.Single(layer => layer.Kind == OmsiLayerKind.CyclePath);
                if (setback > 0)
                {
                    definition.Mouths[0].UpstreamLayers.Set(cycle, OmsiLayerBehaviour.ContinuesAcross, setback);
                    definition.Mouths[0].DownstreamLayers.Set(cycle, OmsiLayerBehaviour.ContinuesAcross, setback);
                }
                var piece = Make(OmsiRoadPieceLayoutTests.A1Main, OmsiRoadPieceLayoutTests.NarrowSide, definition, Chained(OmsiRoadPieceLayoutTests.Spline(100), 0));
                var layout = piece.Model.Layout;
                var across = layout.Shapes.Single(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth && shape.Kind == OmsiLayerKind.CyclePath);
                // Both textures are the same asphalt here, so the mouth's own triangles are checked: none lies on the cycle path.
                var mouthArea = 0.0;
                foreach (var triangle in piece.Model.MouthTriangles)
                {
                    var cx = (triangle[0] + triangle[2] + triangle[4]) / 3.0;
                    var cy = (triangle[1] + triangle[3] + triangle[5]) / 3.0;
                    mouthArea += 0.5 * ((triangle[2] - triangle[0]) * (triangle[5] - triangle[1]) - (triangle[3] - triangle[1]) * (triangle[4] - triangle[0]));
                    Assert.IsFalse(Inside(across.Points, cx, cy) && Distance(across.Points, cx, cy) > 0.01, "the mouth overlaps the cycle path across it");
                    for (var corner = 0; corner < 3; corner++)
                        Assert.IsFalse(Inside(across.Points, triangle[corner * 2], triangle[corner * 2 + 1]) &&
                                       Distance(across.Points, triangle[corner * 2], triangle[corner * 2 + 1]) > 0.01, "a mouth point lies on the cycle path");
                }
                var outline = OmsiRoadPieceLayout.SignedArea(layout.MouthSurface.Points);
                var acrossInMouth = OmsiRoadPieceLayout.SignedArea(across.Points);
                Assert.Greater(mouthArea, 10.0);
                Assert.Less(mouthArea, outline - 0.5 * acrossInMouth, "the mouth gave up the cycle path's room");
                var gaps = layout.Shapes.Where(shape => shape.Part == OmsiRoadPieceShapePart.SetbackGap).ToList();
                Assert.AreEqual(setback > 0 ? 2 : 0, gaps.Count, "setback gaps");
                foreach (var gap in gaps)
                {
                    Assert.IsTrue(OmsiRoadPieceLayout.IsSimple(gap.Points), gap + " crosses itself");
                    Assert.Greater(OmsiRoadPieceLayout.SignedArea(gap.Points), 0.5, gap + " is closed with area");
                    // The gap is filled with the verge inside the cycle path.
                    Assert.AreEqual(OmsiLayerKind.Verge, gap.Kind);
                }
            }
        }

        [Test]
        public void EveryTextureComesFromTheProfilesAndIsCopied()
        {
            foreach (var piece in Cases())
            {
                var paths = piece.MainProfile.Textures.Concat(piece.SideProfile.Textures).Select(texture => texture.Path).ToList();
                foreach (var mesh in piece.Model.Meshes)
                    Assert.IsTrue(paths.Any(path => string.Equals(System.IO.Path.GetFileName(path), mesh.Texture, StringComparison.OrdinalIgnoreCase)), mesh.Texture);
                foreach (var texture in piece.Model.Generated.Textures)
                    Assert.Contains(texture, paths);
                Assert.AreEqual(piece.Model.Meshes.Count, piece.Model.Generated.Textures.Count);
            }
        }

        [Test]
        public void TheScoCarriesTheDefinitionAndConnectionPointsWithRealHeights()
        {
            var piece = A3(OmsiRoadPieceSide.Right);
            var sco = piece.Model.Generated.Sco;
            Assert.AreEqual(OmsiGeneratedObjectKind.RoadPiece, OmsiGeneratedObjects.KindOf(sco));
            var read = OmsiRoadPieceDefinition.Parse(sco);
            // The definition written is the one given with the keys of the paths made (M1 step 6); the one given is left as it was.
            Assert.AreEqual(piece.Model.Definition.Write(), read.Write());
            Assert.IsEmpty(piece.Definition.PathKeys);
            CollectionAssert.AreEqual(piece.Model.Paths.Keys, read.PathKeys);
            Assert.AreEqual(sco, read.WriteInto(sco), "writing the definition into its own .sco changes nothing");
            var scenery = OmsiSceneryObject.Parse(OmsiTextFile.Encode(sco, OmsiTextEncoding.Windows1252));
            Assert.AreEqual(3, scenery.SplineHelpers.Count);
            var frame = piece.Model.Layout.Frame;
            var spline = piece.Spline;
            for (var end = 0; end < 2; end++)
            {
                var helper = scenery.SplineHelpers[end];
                var distance = end == 0 ? piece.Definition.StartStation : piece.Definition.EndStation;
                Assert.AreEqual(MainPath, helper.SplinePath);
                frame.ToTile(helper.X, helper.Y, out var x, out var y);
                OmsiMapGeometry.GetLocalFrameAt(spline, distance, out var centre, out var heading);
                Assert.AreEqual(centre.X, x, 1e-5);
                Assert.AreEqual(centre.Y, y, 1e-5);
                Assert.AreEqual(spline.HeightAt(distance), helper.Height + frame.OriginHeight, 1e-5);
                var outward = heading * 180.0 / Math.PI + (end == 0 ? 180.0 : 0.0);
                Assert.AreEqual(0.0, Math.IEEERemainder(frame.OriginHeadingRadians * 180.0 / Math.PI + helper.HeadingDegrees - outward, 360.0), 1e-4);
            }
            // The main road climbs, so the ends are not at the origin's height.
            Assert.Greater(Math.Abs(scenery.SplineHelpers[1].Height - scenery.SplineHelpers[0].Height), 1.0);
            Assert.AreEqual(SidePath, scenery.SplineHelpers[2].SplinePath);
            StringAssert.Contains("[collision_mesh]", sco);
            Assert.AreEqual(piece.Model.Paths.Paths.Count, scenery.Paths.Count);
            Assert.Greater(scenery.Paths.Count, 0);
        }

        [Test]
        public void SideLayersWithoutAPartnerStartWithAClosedEndAndAWarning()
        {
            var piece = Make(OmsiRoadPieceLayoutTests.SharedSurface, OmsiRoadPieceLayoutTests.Street, OmsiRoadPieceLayoutTests.Piece(10, 90, 40, OmsiRoadPieceSide.Right, 90),
                Chained(OmsiRoadPieceLayoutTests.Spline(100), 0));
            var warnings = piece.Model.Warnings.Where(warning => warning.Contains("has no partner on the main road")).ToList();
            Assert.AreEqual(2, warnings.Count, string.Join(Environment.NewLine, piece.Model.Warnings));
            Assert.IsTrue(warnings.All(warning => warning.Contains("closed end")));
            // A face stands across each sidewalk at the arm's start: upright triangles there.
            var arm = piece.Model.Layout.Arm;
            var upright = 0;
            foreach (var mesh in piece.Model.Meshes)
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                {
                    var vertices = Enumerable.Range(0, 3).Select(k => mesh.Triangles[index + k]).ToList();
                    var onStart = vertices.All(v => Math.Abs(mesh.Positions[v * 3] * arm.DirectionX + mesh.Positions[v * 3 + 2] * arm.DirectionY - arm.Start) < 1e-6);
                    var heights = vertices.Select(v => mesh.Positions[v * 3 + 1]).ToList();
                    if (onStart && heights.Max() - heights.Min() > 0.05)
                        upright++;
                }
            Assert.GreaterOrEqual(upright, 4);
        }

        [Test]
        public void TheSameInputGivesTheSameFiles()
        {
            var first = A2().Model.Generated;
            var second = A2().Model.Generated;
            Assert.AreEqual(first.Sco, second.Sco);
            Assert.AreEqual(first.Model, second.Model);
        }

        [Test]
        public void APieceThatCannotBeLaidOutGivesNoFiles()
        {
            var definition = OmsiRoadPieceLayoutTests.Piece(10, 90, 40, OmsiRoadPieceSide.Right, 60);
            var model = OmsiRoadPieceGenerator.Build(definition, Sli(OmsiRoadPieceLayoutTests.A1Main), Sli(OmsiRoadPieceLayoutTests.NarrowSide),
                OmsiRoadPieceLayoutTests.Spline(100), new OmsiSplineRecord { Height = 20, EndHeight = 20, LengthMeters = 50 });
            Assert.IsFalse(model.IsBuilt);
            Assert.IsNull(model.Generated);
            Assert.IsNotEmpty(model.Errors);
        }

        /// <summary>How far the piece's vertices near a cut lie past it along the road leaving there (positive outwards), within a width across.</summary>
        private static List<double> PastTheCut(OmsiRoadPieceModel model, double x, double y, double headingRadians, double halfWidth)
        {
            var result = new List<double>();
            double dx = Math.Sin(headingRadians), dy = Math.Cos(headingRadians);
            foreach (var vertex in ModelVertices(model))
            {
                var along = (vertex.X - x) * dx + (vertex.Y - y) * dy;
                var across = (vertex.X - x) * dy - (vertex.Y - y) * dx;
                if (Math.Abs(across) <= halfWidth && Math.Abs(along) < 1.0)
                    result.Add(along);
            }
            return result;
        }

        [Test]
        public void TheEndRowsReachJustUnderTheAdjoiningSplinesAndTheConnectionsStayAtTheEnds()
        {
            Assert.Greater(OmsiRoadPieceGenerator.EndOverlap, 0.0);
            Assert.LessOrEqual(OmsiRoadPieceGenerator.EndOverlap, 0.02);
            foreach (var piece in Cases())
            {
                var model = piece.Model;
                var frame = model.Layout.Frame;
                var name = piece.Main + " " + piece.Definition.Mouths[0].Side;
                foreach (var atStart in new[] { true, false })
                {
                    var distance = frame.StartDistance + (atStart ? 0.0 : frame.Length);
                    OmsiMapGeometry.GetLocalFrameAt(piece.Spline, distance, out var end, out var heading);
                    var past = PastTheCut(model, end.X, end.Y, heading + (atStart ? Math.PI : 0.0), 15.0);
                    Assert.AreEqual(OmsiRoadPieceGenerator.EndOverlap, past.Max(), 1e-6, name + (atStart ? " start" : " end"));
                    // The connection point stays on the cut, with the road's height there.
                    var connection = model.Connections[atStart ? 0 : 1];
                    frame.ToTile(connection.X, connection.Y, out var cx, out var cy);
                    Assert.AreEqual(end.X, cx, 1e-6, name);
                    Assert.AreEqual(end.Y, cy, 1e-6, name);
                    Assert.AreEqual(piece.Spline.HeightAt(distance), connection.Height + frame.OriginHeight, 1e-6, name);
                }
                // The arm reaches the overlap past the port; the port's connection point stays on the port.
                var arm = model.Layout.Arm;
                var portPast = PastTheCut(model, arm.PortTileX, arm.PortTileY, arm.PortHeadingRadians, 3.0);
                Assert.AreEqual(OmsiRoadPieceGenerator.EndOverlap, portPast.Max(), 1e-6, name + " port");
                var port = model.Connections[2];
                Assert.AreEqual(arm.Port.X, port.X, 1e-9);
                Assert.AreEqual(arm.Port.Y, port.Y, 1e-9);
                Assert.AreEqual(arm.Port.H, port.Height, 1e-9);
                Assert.AreEqual(3, model.Connections.Count);
            }
        }

        [Test]
        public void TheOverlapSinksTowardsItsFarEdge()
        {
            var piece = A1();
            var frame = piece.Model.Layout.Frame;
            var distance = frame.StartDistance + frame.Length;
            OmsiMapGeometry.GetLocalFrameAt(piece.Spline, distance, out var end, out var heading);
            double dx = Math.Sin(heading), dy = Math.Cos(heading);
            var vertices = ModelVertices(piece.Model);
            var far = vertices.Where(vertex => Math.Abs((vertex.X - end.X) * dx + (vertex.Y - end.Y) * dy - OmsiRoadPieceGenerator.EndOverlap) < 1e-6).ToList();
            Assert.IsNotEmpty(far);
            foreach (var vertex in far)
            {
                // The vertex on the cut straight behind it, with the same texture and u.
                var near = vertices.Where(other => other.Texture == vertex.Texture && Math.Abs(other.U - vertex.U) < 1e-9 &&
                                                   Math.Abs((other.X - end.X) * dx + (other.Y - end.Y) * dy) < 1e-6 &&
                                                   Math.Abs((other.X - vertex.X) * dy - (other.Y - vertex.Y) * dx) < 1e-6).ToList();
                Assert.IsNotEmpty(near);
                var climb = piece.Spline.GradientAtPercent(distance) / 100.0 * OmsiRoadPieceGenerator.EndOverlap;
                Assert.IsTrue(near.Any(other => Math.Abs(vertex.H - (other.H + climb - OmsiRoadPieceGenerator.EndOverlapDrop)) < 1e-4), "the overlap does not sink");
            }
        }

        [TestCase(OmsiRoadPieceSide.Right)]
        [TestCase(OmsiRoadPieceSide.Left)]
        public void OnASlopedMainRoadThePortIsLevelAcrossAndItsLipReachesUnderTheSideRoad(OmsiRoadPieceSide mouthSide)
        {
            // As the road builder inserts a piece: no side spline yet, the main road climbing 2 %, the mouth at 75°. The side spline it
            // then lays from the port has no cant, so the port must be level across, or a step opens on its low side (Grundorf, seam 3).
            var piece = Make(OmsiRoadPieceLayoutTests.A1Main, OmsiRoadPieceLayoutTests.WideSide, OmsiRoadPieceLayoutTests.Piece(10, 90, 40, mouthSide, 75),
                OmsiRoadPieceLayoutTests.Spline(100, 0.0, 2.0, 2.0));
            var arm = piece.Model.Layout.Arm;
            Assert.AreEqual(0.0, arm.PortCantPercent, 1e-9);
            var sideSpline = new OmsiSplineRecord
            {
                LocalX = arm.PortTileX, LocalY = arm.PortTileY, HeadingDegrees = arm.PortHeadingRadians * 180.0 / Math.PI, Height = arm.PortHeight,
                EndHeight = arm.PortHeight + 0.4 * arm.PortGradientPercent, GradientStartPercent = arm.PortGradientPercent,
                GradientEndPercent = arm.PortGradientPercent, LengthMeters = 40
            };
            double dx = Math.Sin(arm.PortHeadingRadians), dy = Math.Cos(arm.PortHeadingRadians);
            // The side spline's own first row, across the port: every point with its height.
            var start = new List<double[]>();
            foreach (var surface in OmsiSplineSurface.Build(sideSpline, piece.SideProfile, true, false, false))
                for (var index = 0; index < surface.VertexCount; index++)
                {
                    double x = surface.Positions[index * 3], h = surface.Positions[index * 3 + 1], y = surface.Positions[index * 3 + 2];
                    if (Math.Abs((x - arm.PortTileX) * dx + (y - arm.PortTileY) * dy) < 1e-6)
                        start.Add(new[] { (x - arm.PortTileX) * dy - (y - arm.PortTileY) * dx, h });
                }
            Assert.IsNotEmpty(start);
            var climb = arm.PortGradientPercent / 100.0 * OmsiRoadPieceGenerator.EndOverlap;
            var port = 0;
            var lip = 0;
            foreach (var vertex in ModelVertices(piece.Model))
            {
                var along = (vertex.X - arm.PortTileX) * dx + (vertex.Y - arm.PortTileY) * dy;
                var across = (vertex.X - arm.PortTileX) * dy - (vertex.Y - arm.PortTileY) * dx;
                if (Math.Abs(along) < 1e-6)
                {
                    port++;
                    Assert.IsTrue(start.Any(point => Math.Abs(point[0] - across) < 1e-4 && Math.Abs(point[1] - vertex.H) < 1e-4),
                        "the port does not meet the side spline at " + across.ToString("0.###") + ", " + vertex.H.ToString("0.####"));
                }
                else if (Math.Abs(along - OmsiRoadPieceGenerator.EndOverlap) < 1e-6)
                {
                    lip++;
                    Assert.IsTrue(start.Any(point => Math.Abs(point[0] - across) < 1e-4 &&
                                                     Math.Abs(point[1] + climb - OmsiRoadPieceGenerator.EndOverlapDrop - vertex.H) < 1e-4),
                        "the lip does not lie just under the side spline at " + across.ToString("0.###") + ", " + vertex.H.ToString("0.####"));
                }
            }
            Assert.Greater(port, 0);
            Assert.Greater(lip, 0);
        }

        [Test]
        public void OnlyUpFacingStripsGetAnEndLip()
        {
            var flat = new OmsiProfileStrip();
            flat.Points.Add(new OmsiProfilePoint { X = 3.0, Height = 0.15 });
            flat.Points.Add(new OmsiProfilePoint { X = 5.5, Height = 0.17 });
            var face = new OmsiProfileStrip();
            face.Points.Add(new OmsiProfilePoint { X = 5.5, Height = 0.17 });
            face.Points.Add(new OmsiProfilePoint { X = 5.52, Height = -0.3 });
            Assert.IsTrue(OmsiRoadPieceGenerator.LipsOver(flat));
            Assert.IsFalse(OmsiRoadPieceGenerator.LipsOver(face));

            // No side face in the lip of a real piece: no triangle edge along its far edge is steep.
            var piece = A1();
            var frame = piece.Model.Layout.Frame;
            var distance = frame.StartDistance + frame.Length;
            OmsiMapGeometry.GetLocalFrameAt(piece.Spline, distance, out var end, out var heading);
            double dx = Math.Sin(heading), dy = Math.Cos(heading);
            var edges = 0;
            foreach (var mesh in piece.Model.Meshes)
            {
                bool Far(int vertex, out double lateral, out double height)
                {
                    frame.ToTile(mesh.Positions[vertex * 3], mesh.Positions[vertex * 3 + 2], out var x, out var y);
                    lateral = (x - end.X) * dy - (y - end.Y) * dx;
                    height = mesh.Positions[vertex * 3 + 1];
                    return Math.Abs((x - end.X) * dx + (y - end.Y) * dy - OmsiRoadPieceGenerator.EndOverlap) < 1e-6;
                }
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                    for (var corner = 0; corner < 3; corner++)
                    {
                        if (!Far(mesh.Triangles[index + corner], out var lateralA, out var heightA) ||
                            !Far(mesh.Triangles[index + (corner + 1) % 3], out var lateralB, out var heightB))
                            continue;
                        edges++;
                        Assert.LessOrEqual(Math.Abs(heightA - heightB), Math.Abs(lateralA - lateralB) + 1e-6,
                                           "a steep face in the end lip at " + lateralA.ToString("0.###"));
                    }
            }
            Assert.Greater(edges, 0);
        }

        private static OmsiObjectRecord Placed(OmsiRoadPieceModel model)
        {
            var frame = model.Layout.Frame;
            return new OmsiObjectRecord
            {
                AssetPath = "piece.sco", LocalX = frame.OriginTileX, LocalY = frame.OriginTileY, Height = frame.OriginHeight,
                HeadingDegrees = frame.OriginHeadingRadians * 180.0 / Math.PI
            };
        }

        /// <summary>The main road before and after the piece and the side road from its port (turned by <paramref name="sideTurnDegrees"/>), as the map joins them.</summary>
        private static List<OmsiSplineRecord> JoinedSplines(Case piece, double sideTurnDegrees)
        {
            var definition = piece.Definition;
            var before = OmsiRoadPieceGenerator.Section(piece.Spline, 0.0, definition.StartStation);
            var after = OmsiRoadPieceGenerator.Section(piece.Spline, definition.EndStation, piece.Spline.LengthMeters);
            var arm = piece.Model.Layout.Arm;
            var side = new OmsiSplineRecord
            {
                LocalX = arm.PortTileX, LocalY = arm.PortTileY, HeadingDegrees = arm.PortHeadingRadians * 180.0 / Math.PI + sideTurnDegrees,
                Height = arm.PortHeight, EndHeight = arm.PortHeight, LengthMeters = 40
            };
            return new List<OmsiSplineRecord> { before, after, side };
        }

        private static string Describe(List<OmsiRoadPiecePortMismatch> ports)
        {
            return string.Join(", ", ports.Select(port => port.ConnectionIndex + ": off " + port.OffsetMeters + " m, turned " + port.TurnDegrees + "°, up " + port.HeightMeters + " m"));
        }

        [Test]
        public void ACleanPieceMeetsAllItsRoads()
        {
            foreach (var piece in new[] { A1(), A1(OmsiRoadPieceSide.Left), A3(OmsiRoadPieceSide.Right), A3(OmsiRoadPieceSide.Left) })
            {
                var ports = OmsiRoadPieceEditing.CheckPorts(piece.Model, Placed(piece.Model), JoinedSplines(piece, 0.0));
                Assert.IsEmpty(ports, piece.Main + " " + piece.Definition.Mouths[0].Side + ": " + Describe(ports));
            }
        }

        [Test]
        public void ASideRoadTurnedAfterBuildingIsReported()
        {
            var piece = A1();
            var ports = OmsiRoadPieceEditing.CheckPorts(piece.Model, Placed(piece.Model), JoinedSplines(piece, 1.98));
            Assert.AreEqual(1, ports.Count, Describe(ports));
            Assert.IsTrue(ports[0].IsPort);
            Assert.AreEqual(1.98, ports[0].TurnDegrees, 1e-6);
            Assert.Less(ports[0].OffsetMeters, 1e-6);
            // A few centimetres off is reported too.
            var shifted = JoinedSplines(piece, 0.0);
            shifted[2].LocalX += 0.05;
            var moved = OmsiRoadPieceEditing.CheckPorts(piece.Model, Placed(piece.Model), shifted);
            Assert.AreEqual(1, moved.Count, Describe(moved));
            Assert.AreEqual(0.05, moved[0].OffsetMeters, 1e-6);
            // A road ending farther away than the search reach is not joined, so not reported.
            var far = JoinedSplines(piece, 0.0);
            far[2].LocalX += 1.0;
            Assert.IsEmpty(OmsiRoadPieceEditing.CheckPorts(piece.Model, Placed(piece.Model), far));
        }

        [Test]
        public void AnUnrelatedSplineEndNearAPortIsNotReported()
        {
            var piece = A1();
            var splines = JoinedSplines(piece, 0.0);
            var arm = piece.Model.Layout.Arm;
            // A parallel track starting 0.2 m beside the port, nearer than nothing but leaving at a different heading.
            splines.Insert(0, new OmsiSplineRecord
            {
                LocalX = arm.PortTileX + 0.2, LocalY = arm.PortTileY, HeadingDegrees = arm.PortHeadingRadians * 180.0 / Math.PI + 35.0,
                Height = arm.PortHeight, EndHeight = arm.PortHeight, LengthMeters = 30
            });
            var ports = OmsiRoadPieceEditing.CheckPorts(piece.Model, Placed(piece.Model), splines);
            Assert.IsEmpty(ports, Describe(ports));
            // Without the real side road, the unrelated end is the only candidate and is reported.
            splines.RemoveAt(splines.Count - 1);
            var alone = OmsiRoadPieceEditing.CheckPorts(piece.Model, Placed(piece.Model), splines);
            Assert.AreEqual(1, alone.Count, Describe(alone));
            Assert.AreEqual(0.2, alone[0].OffsetMeters, 1e-6);
        }

        // ---- Crossing (Gehwegüberfahrt, M1.9) ----

        /// <summary>A street with a parking verge between carriageway and kerb, as the Debstedter Straße in Bremenhaven.</summary>
        internal const string VergeStreet = "walk 2 | drive 3.5 back | drive 3.5 | parking 2.5 | walk 2";

        /// <summary>The verge street with its sidewalk on the mouth's side running across a shared-surface side road (Driftweg).</summary>
        private static Case Driveway(OmsiRoadPieceSide side)
        {
            var spline = Chained(OmsiRoadPieceLayoutTests.Spline(120, 0, 2, 2), 3.25);
            var main = OmsiRoadPieceLayoutTests.Layers(VergeStreet);
            var definition = OmsiRoadPieceLayoutTests.Piece(20, 80, 40, side, 90);
            var sidewalk = (side == OmsiRoadPieceSide.Right ? main.RightSide : main.LeftSide).Single(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            definition.Mouths[0].UpstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross);
            definition.Mouths[0].DownstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross);
            return Make(VergeStreet, OmsiRoadPieceLayoutTests.SharedSurface, definition, spline);
        }

        /// <summary>A vertical face: two vertices of a triangle at one plan position; its station, t, height and texture.</summary>
        private struct Face
        {
            public double S, T, Height;
            public string Texture;
        }

        private static List<Face> VerticalFaces(OmsiRoadPieceModel model)
        {
            var frame = model.Layout.Frame;
            var faces = new List<Face>();
            foreach (var mesh in model.Meshes)
            {
                var p = mesh.Positions;
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                    for (var corner = 0; corner < 3; corner++)
                    {
                        var a = mesh.Triangles[index + corner];
                        var b = mesh.Triangles[index + (corner + 1) % 3];
                        if (Math.Abs(p[a * 3] - p[b * 3]) > 1e-6 || Math.Abs(p[a * 3 + 2] - p[b * 3 + 2]) > 1e-6)
                            continue;
                        var height = Math.Abs(p[a * 3 + 1] - p[b * 3 + 1]);
                        if (height < 1e-4)
                            continue;
                        frame.ToCurve(p[a * 3], p[a * 3 + 2], out var s, out var t);
                        faces.Add(new Face { S = s, T = t, Height = height, Texture = mesh.Texture });
                    }
            }
            return faces;
        }

        [TestCase(OmsiRoadPieceSide.Right)]
        [TestCase(OmsiRoadPieceSide.Left)]
        public void ASidewalkAcrossTheMouthKeepsItsKerbLoweredWithTransitions(OmsiRoadPieceSide side)
        {
            var piece = Driveway(side);
            var layout = piece.Model.Layout;
            var frame = layout.Frame;
            var main = OmsiRoadPieceLayoutTests.Layers(VergeStreet);
            var mouthSide = side == OmsiRoadPieceSide.Right ? main.RightSide : main.LeftSide;
            var kerb = mouthSide.Single(layer => layer.Kind == OmsiLayerKind.Kerb);
            var sidewalk = mouthSide.Single(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            var crossing = layout.Crossing;
            Assert.IsNotNull(crossing, "the sidewalk behind the verge is a crossing");
            Assert.AreEqual(sidewalk.Index, crossing.LayerIndex);
            Assert.AreEqual(kerb.Index, crossing.KerbIndex);
            Assert.IsFalse(piece.Model.Warnings.Any(warning => warning.Contains("kerb ends")), string.Join("\n", piece.Model.Warnings));
            Assert.Greater(crossing.LoweredTo - crossing.LoweredFrom, 3.0);
            Assert.AreEqual(OmsiRoadPieceCrossing.TransitionLength, crossing.LoweredFrom - crossing.TransitionFrom, 1e-6);
            Assert.AreEqual(OmsiRoadPieceCrossing.TransitionLength, crossing.TransitionTo - crossing.LoweredTo, 1e-6);
            // The layout's kerb runs on unbroken: before, across and after the mouth, at full height outside the transitions and lowered
            // to 3 cm over the carriageway between the corners.
            var kerbShapes = layout.Shapes.Where(shape => shape.Role == OmsiRoadPieceShapeRole.MainLayer && shape.LayerIndex == kerb.Index).ToList();
            CollectionAssert.AreEquivalent(new[] { OmsiRoadPieceShapePart.BeforeMouth, OmsiRoadPieceShapePart.AcrossMouth, OmsiRoadPieceShapePart.AfterMouth },
                kerbShapes.Select(shape => shape.Part));
            foreach (var point in kerbShapes.SelectMany(shape => shape.Points))
            {
                var road = frame.SurfaceHeight(point.S, point.T) + layout.MainRoadHeight;
                if (point.S >= crossing.LoweredFrom - 1e-6 && point.S <= crossing.LoweredTo + 1e-6)
                    Assert.AreEqual(road + OmsiRoadPieceCrossing.LoweredRise, point.H, 1e-6, "lowered at s " + point.S);
                else if (point.S <= crossing.TransitionFrom || point.S >= crossing.TransitionTo)
                    Assert.AreEqual(road + kerb.Height - layout.MainRoadHeight, point.H, 1e-6, "full height at s " + point.S);
            }
            // The model's kerb face runs from the start of one transition to the end of the other without a gap, in the kerb's texture,
            // as tall as the kerb at the transitions' outer ends and 3 cm between the corners.
            var faces = VerticalFaces(piece.Model);
            var kerbFaces = faces.Where(face => Math.Abs(face.T - kerb.Left) < 1e-3).OrderBy(face => face.S).ToList();
            Assert.IsNotEmpty(kerbFaces);
            Assert.AreEqual(1, kerbFaces.Select(face => face.Texture).Distinct().Count());
            Assert.AreEqual(crossing.TransitionFrom, kerbFaces.First().S, 1e-3);
            Assert.AreEqual(crossing.TransitionTo, kerbFaces.Last().S, 1e-3);
            for (var index = 1; index < kerbFaces.Count; index++)
                Assert.Less(kerbFaces[index].S - kerbFaces[index - 1].S, 1.5, "a gap in the kerb at s " + kerbFaces[index - 1].S);
            Assert.AreEqual(kerb.Height - layout.MainRoadHeight, kerbFaces.First().Height, 1e-3);
            Assert.AreEqual(kerb.Height - layout.MainRoadHeight, kerbFaces.Last().Height, 1e-3);
            foreach (var face in kerbFaces.Where(face => face.S >= crossing.LoweredFrom - 1e-6 && face.S <= crossing.LoweredTo + 1e-6))
                Assert.AreEqual(OmsiRoadPieceCrossing.LoweredRise, face.Height, 1e-3, "lowered face at s " + face.S);
            // Across the mouth nothing stands up higher than the lowered kerb: no wall at the sidewalk's edges, none towards the side road.
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            foreach (var face in faces.Where(face => face.S > crossing.LoweredFrom + 1e-3 && face.S < crossing.LoweredTo - 1e-3 && sigma * face.T > sigma * kerb.Left - 1e-3))
                Assert.LessOrEqual(face.Height, OmsiRoadPieceCrossing.LoweredRise + 1e-3, "a face of " + face.Height + " m at s " + face.S + ", t " + face.T);
            // Beyond the sidewalk the mouth ramps down to its own level at 1 in 10.
            Assert.AreEqual((sidewalk.Height - layout.BaseHeight) / OmsiRoadPieceLayout.RampGradient, crossing.OuterRampWidth, 1e-6);
        }

        [TestCase(OmsiRoadPieceSide.Right)]
        [TestCase(OmsiRoadPieceSide.Left)]
        public void TurnsOverACrossingFollowItsSurface(OmsiRoadPieceSide side)
        {
            var piece = Driveway(side);
            var layout = piece.Model.Layout;
            var frame = layout.Frame;
            var crossing = layout.Crossing;
            var sigma = crossing.Sigma;
            var checkedPoints = 0;
            for (var index = 0; index < piece.Model.Paths.Paths.Count; index++)
            {
                var key = piece.Model.Paths.Keys[index];
                if (!key.Contains(">"))
                    continue;
                var path = piece.Model.Paths.Paths[index];
                var record = new OmsiSplineRecord
                {
                    LocalX = path.X, LocalY = path.Y, HeadingDegrees = path.HeadingDegrees, RadiusMeters = path.RadiusMeters, LengthMeters = path.LengthMeters,
                    Height = path.Height, GradientStartPercent = path.GradientStart * 100.0, GradientEndPercent = path.GradientEnd * 100.0
                };
                for (var step = 0; step <= 10; step++)
                {
                    var along = path.LengthMeters * step / 10.0;
                    OmsiMapGeometry.GetLocalFrameAt(record, along, out var point, out _);
                    frame.ToCurve(point.X, point.Y, out var s, out var t);
                    // Over the crossing, the ramps beside it and the mouth beyond (the main carriageway keeps its own lanes' heights).
                    if (sigma * t < sigma * crossing.InnerT + 0.05 || sigma * t > sigma * crossing.OuterT + crossing.OuterRampWidth + 1.0)
                        continue;
                    // Up to the 3 cm lip of the lowered kerb, which the path rolls over in its first decimetres.
                    var lip = sigma * t < sigma * crossing.InnerT + 0.3 ? OmsiRoadPieceCrossing.LoweredRise : 0.0;
                    Assert.AreEqual(layout.SurfaceAt(point.X, point.Y), record.HeightAt(along), 0.02 + lip, key + " at " + along.ToString("0.00") + " m (t " + t.ToString("0.00") + ")");
                    checkedPoints++;
                }
            }
            Assert.Greater(checkedPoints, 20);
            // At least one turn runs up the ramp onto the sidewalk's level.
            Assert.IsTrue(piece.Model.Paths.Keys.Any(key => key.Contains(">") && key.EndsWith(".3", StringComparison.Ordinal)), string.Join(" ", piece.Model.Paths.Keys));
        }
    }
}
