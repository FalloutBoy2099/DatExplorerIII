namespace DatExplorerIII.Tests
{
	using System;
	using System.Collections.Generic;
	using System.Linq;
	using DatExplorerIII.Models.Graphics;
	using DatExplorerIII.ViewModels.Viewer;
	using Xunit;

	/// <summary>The playing of an animation made of whole pictures (an animated WebP): its delays, its loops, and its export.</summary>
	public sealed class AnimationPlaybackTests
	{
		private static List<PixelImage> Pictures(Int32 count) => Enumerable.Range(0, count).Select(i => new PixelImage(2, 2, Enumerable.Repeat((Byte)(i * 40), 16).ToArray())).ToList();

		private static (ImageViewerViewModel Image, ManualTimer Timer) Create()
		{
			ManualUiThread thread = new();
			ImageViewerViewModel image = new(thread);
			return (image, thread.Created.Single());
		}

		[Fact]
		public void Frames_PlayWithTheDelayOfEachPicture_AndLoopForEver()
		{
			(ImageViewerViewModel image, ManualTimer timer) = Create();
			image.ShowFrames(Pictures(3), [100, 250, 40], "info", 0);

			Assert.True(image.IsAnimated);
			Assert.True(timer.IsRunning);
			Assert.Equal(100, timer.Interval.TotalMilliseconds);
			Assert.Equal(3, image.FrameCount);

			timer.Raise();
			Assert.Equal(1, image.CurrentFrame);
			Assert.Equal(250, timer.Interval.TotalMilliseconds);
			timer.Raise();
			Assert.Equal(40, timer.Interval.TotalMilliseconds);
			timer.Raise();
			Assert.Equal(0, image.CurrentFrame);
			Assert.True(timer.IsRunning);
		}

		[Fact]
		public void Frames_OfZeroDuration_AreShownAtAUsualSpeed()
		{
			(ImageViewerViewModel image, ManualTimer timer) = Create();
			image.ShowFrames(Pictures(2), [0, 0], "info");
			Assert.True(timer.Interval.TotalMilliseconds >= 20);
		}

		[Fact]
		public void Frames_StopOnTheLastPicture_AfterTheirLoops()
		{
			(ImageViewerViewModel image, ManualTimer timer) = Create();
			image.ShowFrames(Pictures(3), [50, 50, 50], "info", 2);

			// Two loops of three pictures: the fifth step shows the last picture of the second loop, the sixth ends it.
			for (Int32 i = 0; i < 5; i++)
			{
				timer.Raise();
				Assert.True(timer.IsRunning);
			}

			Assert.Equal(2, image.CurrentFrame);
			timer.Raise();
			Assert.False(timer.IsRunning);
			Assert.Equal(2, image.CurrentFrame);

			// Played again, it starts from its first picture.
			image.PlayCommand.Execute(null);
			Assert.True(timer.IsRunning);
			Assert.Equal(0, image.CurrentFrame);
		}

		[Fact]
		public void GetAnimation_GivesThePicturesAndTheirDelays()
		{
			(ImageViewerViewModel image, _) = Create();
			image.ShowFrames(Pictures(3), [10, 20, 30], "info", 4);
			var animation = image.GetAnimation();
			Assert.NotNull(animation);
			Assert.Equal(3, animation.Value.Frames.Count);
			Assert.Equal([10, 20, 30], animation.Value.Durations);
			Assert.Equal(4, animation.Value.LoopCount);

			image.ShowBitmap(new PixelImage(2, 2, new Byte[16]));
			Assert.Null(image.GetAnimation());
		}
	}
}
