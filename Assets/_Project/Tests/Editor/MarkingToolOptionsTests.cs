using NUnit.Framework;
using OmsiMapEditor.Core.Localization;
using OmsiMapEditor.OMSI;
using OmsiMapEditor.UI;
using UnityEngine;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// What the markings panel holds for Auto markings at a road piece (ADR 106, markings at road pieces, stage E8): the switches start from
    /// what the piece holds, the edge line choice is always given, the give-way marking is kept for the user.
    /// </summary>
    public sealed class MarkingToolOptionsTests
    {
        private const string GiveWayKey = "Mapforge.MarkingGiveWay";

        private TranslationManager previous;
        private string savedGiveWay;

        [SetUp]
        public void UseEnglish()
        {
            previous = Loc.Manager;
            var manager = new TranslationManager(TooltipTextTests.LocalesFolder());
            Assert.That(manager.SetLanguage("en-US"), Is.True);
            Loc.Manager = manager;
            savedGiveWay = PlayerPrefs.HasKey(GiveWayKey) ? PlayerPrefs.GetString(GiveWayKey) : null;
            PlayerPrefs.DeleteKey(GiveWayKey);
        }

        [TearDown]
        public void RestoreUser()
        {
            Loc.Manager = previous;
            if (savedGiveWay != null)
                PlayerPrefs.SetString(GiveWayKey, savedGiveWay);
            else
                PlayerPrefs.DeleteKey(GiveWayKey);
        }

        [Test]
        public void AutoStartsWithAGiveWayLineAndBothSwitchesOff()
        {
            var options = new MarkingToolOptions().PieceAutoOptions;

            Assert.That(options.GiveWay, Is.EqualTo(OmsiGiveWayMarking.Line));
            Assert.That(options.RedCycleCrossing, Is.False);
            Assert.That(options.CutEdgeLine.HasValue, Is.True);
            Assert.That(options.CutEdgeLine.Value, Is.False);
        }

        [Test]
        public void TheSwitchesTakeWhatThePieceHoldsAndTheEdgeLineChoiceIsNeverOpen()
        {
            var panel = new MarkingToolOptions();

            panel.ShowPieceAuto(true, new OmsiPieceMarkingOptions { RedCycleCrossing = true, CutEdgeLine = true }, true);
            Assert.That(panel.PieceAutoOptions.RedCycleCrossing, Is.True);
            Assert.That(panel.PieceAutoOptions.CutEdgeLine, Is.EqualTo(true));

            panel.ShowPieceAuto(true, new OmsiPieceMarkingOptions { RedCycleCrossing = false, CutEdgeLine = false }, true);
            Assert.That(panel.PieceAutoOptions.RedCycleCrossing, Is.False);
            Assert.That(panel.PieceAutoOptions.CutEdgeLine, Is.EqualTo(false));
        }

        [Test]
        public void AProfileWithoutAnEdgeLineKeepsTheEdgeLineSwitchOffAndOutOfReach()
        {
            var panel = new MarkingToolOptions();

            panel.ShowPieceAuto(true, new OmsiPieceMarkingOptions { CutEdgeLine = true }, false);
            Assert.That(panel.PieceAutoOptions.CutEdgeLine, Is.EqualTo(false));
            panel.SetPieceAutoSwitches(null, true);
            Assert.That(panel.PieceAutoOptions.CutEdgeLine, Is.EqualTo(false), "a switch that cannot be used stays off");
        }

        [Test]
        public void TheGiveWayMarkingIsKeptForTheUserAndSurvivesAPresetFromAPiece()
        {
            var first = new MarkingToolOptions();
            first.ChooseGiveWay(OmsiGiveWayMarking.Both);
            first.ShowPieceAuto(true, new OmsiPieceMarkingOptions { GiveWay = OmsiGiveWayMarking.Line }, true);
            Assert.That(first.PieceAutoOptions.GiveWay, Is.EqualTo(OmsiGiveWayMarking.Both), "the preset of a piece does not change the user's choice");

            var next = new MarkingToolOptions();
            Assert.That(next.PieceAutoOptions.GiveWay, Is.EqualTo(OmsiGiveWayMarking.Both));
            next.ChooseGiveWay(OmsiGiveWayMarking.Teeth);
            Assert.That(new MarkingToolOptions().PieceAutoOptions.GiveWay, Is.EqualTo(OmsiGiveWayMarking.Teeth));
        }

        [Test]
        public void AGarbledSavedChoiceFallsBackToTheGiveWayLine()
        {
            PlayerPrefs.SetString(GiveWayKey, "42");

            Assert.That(new MarkingToolOptions().PieceAutoOptions.GiveWay, Is.EqualTo(OmsiGiveWayMarking.Line));
        }
    }
}
