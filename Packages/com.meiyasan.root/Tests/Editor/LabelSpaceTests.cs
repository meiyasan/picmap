using NUnit.Framework;
using RootView.EditorTools;
using UnityEngine;

namespace RootView.Tests
{
    /// <summary>What is written over a view gives way by standing.</summary>
    public sealed class LabelSpaceTests
    {
        private const int View = 7;

        [SetUp]
        public void Empty() => LabelSpace.Clear();

        [Test]
        public void ALowerStandingGivesWayToAHigherOneAndNotTheOtherWayRound()
        {
            var magnet = new Rect(100, 100, 80, 14);
            LabelSpace.Take(View, LabelSpace.Magnets, magnet);
            var over = new Rect(150, 104, 40, 14);
            Assert.That(LabelSpace.Free(View, LabelSpace.FieldValues, over), Is.False, "a field value on a magnet's name");
            Assert.That(LabelSpace.Free(View, LabelSpace.PartNames, over), Is.False, "a part's name on a magnet's name");
            LabelSpace.Take(View, LabelSpace.PartNames, new Rect(300, 300, 60, 14));
            Assert.That(LabelSpace.Free(View, LabelSpace.Magnets, new Rect(310, 302, 60, 14)), Is.True, "a magnet's name is not kept off by a part's");
            Assert.That(LabelSpace.Free(View, LabelSpace.FieldValues, new Rect(400, 100, 40, 14)), Is.True, "clear of everything");
        }

        [Test]
        public void WhatAWriterWroteBeforeIsForgottenWhenItDrawsAgainAndEachViewHasItsOwn()
        {
            var name = new Rect(10, 10, 50, 14);
            LabelSpace.Take(View, LabelSpace.Picked, name);
            Assert.That(LabelSpace.Free(View + 1, LabelSpace.PartNames, name), Is.True, "another view");
            Assert.That(LabelSpace.Free(View, LabelSpace.PartNames, name), Is.False);
            LabelSpace.Begin(View, LabelSpace.Picked);
            Assert.That(LabelSpace.Free(View, LabelSpace.PartNames, name), Is.True);
        }

        [Test]
        public void NamesOfOneStandingAreKeptApartOnlyWhenAsked()
        {
            var first = new Rect(0, 0, 40, 14);
            LabelSpace.Take(View, LabelSpace.Magnets, first);
            Assert.That(LabelSpace.Free(View, LabelSpace.Magnets, first), Is.True);
            Assert.That(LabelSpace.FreeAmongItsOwn(View, LabelSpace.Magnets, first), Is.False);
        }
    }
}
