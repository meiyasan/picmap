using NUnit.Framework;
using RootView.EditorTools;
using UnityEngine;

namespace RootView.Tests
{
    /// <summary>A picture without its background: what is taken from the view drawn on black and on white.</summary>
    public sealed class PictureTests
    {
        private static readonly Color32 Black = new Color32(0, 0, 0, 255), White = new Color32(255, 255, 255, 255);

        [Test]
        public void WhatIsTheSameOnBothBackgroundsIsSolidAndWhatIsTheBackgroundIsClear()
        {
            var red = new Color32(200, 30, 20, 255);
            Color32[] picture = PictureExport.Matte(new[] { red, Black }, new[] { red, White }, 2, 1, 1, false);
            Assert.That(picture[0], Is.EqualTo(red), "a solid pixel keeps its colour");
            Assert.That(picture[1].a, Is.EqualTo(0), "the background is clear");
        }

        [Test]
        public void WhatLetsHalfTheBackgroundThroughIsHalfThereInItsOwnColour()
        {
            // Pure green, half covering: on black half as bright, on white half the white added.
            Color32[] picture = PictureExport.Matte(new[] { new Color32(0, 128, 0, 255) }, new[] { new Color32(127, 255, 127, 255) }, 1, 1, 1, false);
            Assert.That(picture[0].a, Is.InRange(127, 129), "half there");
            Assert.That(picture[0].g, Is.GreaterThanOrEqualTo(253), "in its full colour, not darkened by the black it was drawn on");
            Assert.That(picture[0].r, Is.LessThanOrEqualTo(2));
            Assert.That(picture[0].b, Is.LessThanOrEqualTo(2));
        }

        [Test]
        public void LightAddedToTheBackgroundIsKept()
        {
            // Additive blending: the same amount brighter on black; on white there is nothing left to add.
            Color32[] picture = PictureExport.Matte(new[] { new Color32(0, 0, 100, 255) }, new[] { White }, 1, 1, 1, false);
            Assert.That(picture[0].a, Is.GreaterThan(0), "a glow is not lost");
            Assert.That(picture[0].b, Is.GreaterThan(picture[0].r), "and is still blue");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnEdgeDrawnFinerIsAveragedIntoPartCover(bool linear)
        {
            // Two by two drawn for each pixel kept: the left half solid, the right half background.
            var blue = new Color32(10, 20, 220, 255);
            Color32[] onBlack = { blue, Black, blue, Black }, onWhite = { blue, White, blue, White };
            Color32[] picture = PictureExport.Matte(onBlack, onWhite, 2, 2, 2, linear);
            Assert.That(picture.Length, Is.EqualTo(1));
            Assert.That(picture[0].a, Is.InRange(127, 129), "half covered");
            // The colour of what covers it, not mixed with either background.
            Assert.That(picture[0].r, Is.InRange(blue.r - 2, blue.r + 2));
            Assert.That(picture[0].g, Is.InRange(blue.g - 2, blue.g + 2));
            Assert.That(picture[0].b, Is.InRange(blue.b - 2, blue.b + 2));
        }

        [Test]
        public void AnSvgHoldsThePictureAtItsOwnSize()
        {
            string svg = PictureExport.Svg(new byte[] { 1, 2, 3 }, 640, 480);
            Assert.That(svg, Does.Contain("viewBox=\"0 0 640 480\""));
            Assert.That(svg, Does.Contain("href=\"data:image/png;base64,AQID\""));
            Assert.That(() => System.Xml.Linq.XDocument.Parse(svg), Throws.Nothing, "well-formed");
        }

        [Test]
        public void WithoutAWhiteOneThePictureIsSolid()
        {
            var grey = new Color32(40, 50, 60, 255);
            Color32[] picture = PictureExport.Matte(new[] { grey, Black }, null, 2, 1, 1, false);
            Assert.That(picture[0], Is.EqualTo(grey));
            Assert.That(picture[1], Is.EqualTo(Black), "the background as drawn");
        }
    }
}
