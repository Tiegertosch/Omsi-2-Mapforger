using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OmsiMapEditor.Core;

namespace OmsiMapEditor.Tests
{
    public sealed class CatalogFolderTreeTests
    {
        [Test]
        public void BuildComputesRecursiveCountsSortingAndVisibleFlattening()
        {
            var paths = new[]
            {
                @"Splines\Marcel\str_2spur.sli",
                @"Splines\Marcel\Sub\str_narrow.sli",
                @"Splines\AddonA\highway.sli",
                @"Splines\root_spline.sli"
            };

            var tree = CatalogFolderTree.Build("Splines", paths);
            Assert.AreEqual(4, tree.TotalItemCount);
            CollectionAssert.AreEqual(new[] { "AddonA", "Marcel" }, tree.Roots.Select(n => n.Name).ToArray());
            Assert.AreEqual(1, tree.Roots[0].ItemCount);
            Assert.IsFalse(tree.Roots[0].HasChildren);
            Assert.AreEqual(2, tree.Roots[1].ItemCount);
            Assert.IsTrue(tree.Roots[1].HasChildren);
            Assert.AreEqual(1, tree.Roots[1].Children.Count);
            Assert.AreEqual("Sub", tree.Roots[1].Children[0].Name);
            Assert.AreEqual(1, tree.Roots[1].Children[0].ItemCount);

            var collapsed = tree.FlattenVisible(Array.Empty<string>());
            CollectionAssert.AreEqual(new[] { "AddonA", "Marcel" }, collapsed.Select(n => n.Name).ToArray());

            var expanded = tree.FlattenVisible(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"Splines\Marcel" });
            CollectionAssert.AreEqual(new[] { "AddonA", "Marcel", "Sub" }, expanded.Select(n => n.Name).ToArray());
            Assert.AreEqual(1, expanded[2].Depth);
        }

        [Test]
        public void ContainsPathMatchesSubtreeRecursivelyWithMixedSeparators()
        {
            Assert.IsTrue(CatalogFolderTree.ContainsPath("Sceneryobjects", null, @"Sceneryobjects\Buildings\house.sco"));
            Assert.IsTrue(CatalogFolderTree.ContainsPath("Sceneryobjects", "Sceneryobjects", @"Sceneryobjects\Buildings\house.sco"));
            Assert.IsTrue(CatalogFolderTree.ContainsPath("Sceneryobjects", @"Sceneryobjects\Buildings", @"Sceneryobjects/Buildings/Sub/house.sco"));
            Assert.IsFalse(CatalogFolderTree.ContainsPath("Sceneryobjects", @"Sceneryobjects\Build", @"Sceneryobjects\Buildings\house.sco"));
            Assert.IsFalse(CatalogFolderTree.ContainsPath("Sceneryobjects", @"Sceneryobjects\Trees", @"Sceneryobjects\Buildings\house.sco"));
            Assert.IsFalse(CatalogFolderTree.ContainsPath("Sceneryobjects", @"Sceneryobjects\Buildings", null));
        }

        [Test]
        public void EnsureSelectedFolderKeepsEmptySelectionVisible()
        {
            var tree = CatalogFolderTree.Build("Splines", new[] { @"Splines\A\road.sli" }, ensureSelectedFolder: @"Splines\B\Empty");
            CollectionAssert.AreEqual(new[] { "A", "B" }, tree.Roots.Select(n => n.Name).ToArray());
            Assert.AreEqual(0, tree.Roots[1].ItemCount);
            Assert.IsFalse(tree.Roots[1].IsBaseGame);
            Assert.AreEqual("Empty", tree.Roots[1].Children[0].Name);
            Assert.AreEqual(0, tree.Roots[1].Children[0].ItemCount);
        }

        [Test]
        public void IsBaseGameAndIsMarkedDlcRespectSubtreeOwnershipAndPrecedence()
        {
            var paths = new[]
            {
                @"Sceneryobjects\BaseOnly\bench.sco",
                @"Sceneryobjects\Mixed\base.sco",
                @"Sceneryobjects\Mixed\Sub\custom.sco",
                @"Sceneryobjects\DlcPack\station.sco"
            };

            var tree = CatalogFolderTree.Build(
                "Sceneryobjects",
                paths,
                isBaseGame: path => path.IndexOf("base", StringComparison.OrdinalIgnoreCase) >= 0,
                isMarkedDlc: folderPath => folderPath.EndsWith("BaseOnly", StringComparison.OrdinalIgnoreCase)
                    || folderPath.EndsWith("DlcPack", StringComparison.OrdinalIgnoreCase));

            var baseOnly = tree.Roots.Single(n => n.Name == "BaseOnly");
            var mixed = tree.Roots.Single(n => n.Name == "Mixed");
            var dlcPack = tree.Roots.Single(n => n.Name == "DlcPack");

            Assert.IsTrue(baseOnly.IsBaseGame);
            Assert.IsFalse(baseOnly.IsMarkedDlc);

            Assert.IsFalse(mixed.IsBaseGame);
            Assert.IsFalse(mixed.IsMarkedDlc);

            Assert.IsFalse(dlcPack.IsBaseGame);
            Assert.IsTrue(dlcPack.IsMarkedDlc);

            var withoutBasePredicate = CatalogFolderTree.Build(
                "Sceneryobjects",
                paths,
                isMarkedDlc: folderPath => folderPath.EndsWith("DlcPack", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(withoutBasePredicate.Roots.Single(n => n.Name == "BaseOnly").IsBaseGame);
            Assert.IsTrue(withoutBasePredicate.Roots.Single(n => n.Name == "DlcPack").IsMarkedDlc);
        }

        [Test]
        public void DisplayNameHandlesMixedSeparatorsTrailingSlashesAndEmptyInputs()
        {
            Assert.AreEqual("Sub", CatalogFolderTree.DisplayName(@"Splines\Marcel\Sub"));
            Assert.AreEqual("Sub", CatalogFolderTree.DisplayName("Splines/Marcel/Sub/"));
            Assert.AreEqual("Splines", CatalogFolderTree.DisplayName("Splines"));
            Assert.AreEqual(string.Empty, CatalogFolderTree.DisplayName(null));
            Assert.AreEqual(string.Empty, CatalogFolderTree.DisplayName("   "));
        }

        [Test]
        public void BuildHandlesNullAssetsOutOfRootPathsCaseInsensitiveMergeAndMixedExpandedPaths()
        {
            var emptyTree = CatalogFolderTree.Build("Splines", null);
            Assert.AreEqual(0, emptyTree.TotalItemCount);
            CollectionAssert.IsEmpty(emptyTree.Roots);
            CollectionAssert.IsEmpty(emptyTree.FlattenVisible(null));

            var tree = CatalogFolderTree.Build(
                "Splines",
                new[]
                {
                    "Splines/Marcel/a.sli",
                    @"Splines\marcel\Sub\b.sli",
                    @"Sceneryobjects\Ignored\c.sco",
                    null,
                    ""
                });

            Assert.AreEqual(2, tree.TotalItemCount);
            Assert.AreEqual(1, tree.Roots.Count);
            Assert.AreEqual(2, tree.Roots[0].ItemCount);
            Assert.AreEqual("Splines" + Path.DirectorySeparatorChar + "Marcel", tree.Roots[0].Path);

            var visibleNull = tree.FlattenVisible(null);
            CollectionAssert.AreEqual(new[] { "Marcel" }, visibleNull.Select(n => n.Name).ToArray());

            var visibleMixed = tree.FlattenVisible(new[] { "splines/MARCEL/" });
            CollectionAssert.AreEqual(new[] { "Marcel", "Sub" }, visibleMixed.Select(n => n.Name).ToArray());
        }
    }
}
