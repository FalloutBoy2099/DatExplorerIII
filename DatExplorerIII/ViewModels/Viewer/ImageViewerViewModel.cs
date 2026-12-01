namespace DatExplorerIII.ViewModels.Viewer
{
	using System;
	using System.Collections.Generic;
	using System.Globalization;
	using System.IO;
	using System.Linq;
	using System.Windows.Input;
	using Infrastructure;
	using Models.Graphics;
	using Services.Checks;
	using Services.Interface;
	using Services.Media;

	/// <summary>A palette the user can show a picture with.</summary>
	public sealed record PaletteChoice(String Display, Palette Palette)
	{
		public override String ToString() => Display;
	}

	/// <summary>A magnification of the picture; a factor of 0 fits the picture to the window.</summary>
	public sealed record ZoomOption(String Display, Double Factor)
	{
		public override String ToString() => Display;
	}

	/// <summary>
	/// A picture shown in the viewer: an animation or sprite (with the choice of the palette, the direction and the frame),
	/// a full screen picture, or a palette.
	/// </summary>
	public sealed class ImageViewerViewModel : ObservableObject, IDisposable
	{
		private readonly Dictionary<(Int32 Direction, Int32 Frame, Int32 Palette), PixelImage> _cache = [];
		/// <summary>The speed of the animations of a sprite, which the file does not give.</summary>
		private const Int32 SpriteFramesPerSecond = 10;

		/// <summary>The shortest time a picture of an animation stays: files with a duration of zero are shown at a usual speed, as browsers do.</summary>
		private const Int32 MinFrameMilliseconds = 20;

		private readonly IUiTimer _timer;

		private FrmImage? _animation;
		private SprFile? _sprite;
		private SprSequence? _sequence;
		private SprCollection? _collection;
		private IReadOnlyList<String> _animationNames = Array.Empty<String>();
		private Int32 _animationIndex;
		private Int32 _canvasWidth;
		private Int32 _canvasHeight;
		private PixelImage? _picture;
		/// <summary>The pictures of an animation that is made of whole pictures (a WebP), and how long each one stays.</summary>
		private IReadOnlyList<PixelImage> _frames = Array.Empty<PixelImage>();
		private IReadOnlyList<Int32> _frameDurations = Array.Empty<Int32>();
		/// <summary>How many times the animation of whole pictures plays (0 for ever), and how many times it played.</summary>
		private Int32 _loopCount;
		private Int32 _loopsDone;
		private IReadOnlyList<PaletteChoice> _paletteChoices = Array.Empty<PaletteChoice>();
		private PaletteChoice? _selectedPalette;
		private Int32 _direction;
		private IReadOnlyList<Int32> _directions = Array.Empty<Int32>();
		private Int32 _frame;
		private Boolean _isPlaying;
		private ZoomOption _selectedZoom;
		private String _info = String.Empty;
		private EndingImageCheck? _ending;
		private Func<Boolean, String?>? _endingTextSource;
		private Boolean _showEndingText;
		private String _endingText = String.Empty;

		public ImageViewerViewModel(IUiThread uiThread)
		{
			_timer = uiThread.CreateTimer();
			ZoomOptions =
			[
				new ZoomOption(Loc.Get("Str.ZoomFit"), 0),
				new ZoomOption("1×", 1),
				new ZoomOption("2×", 2),
				new ZoomOption("3×", 3),
				new ZoomOption("4×", 4),
				new ZoomOption("6×", 6),
				new ZoomOption("8×", 8),
				new ZoomOption("10×", 10),
				new ZoomOption("12×", 12),
				new ZoomOption("16×", 16),
			];
			_selectedZoom = ZoomOptions.First(option => option.Factor == 1);

			_timer.Tick += (_, _) => NextFrame(true);
			PlayCommand = new RelayCommand(TogglePlay, () => IsAnimated);
			PreviousCommand = new RelayCommand(() => NextFrame(false, -1), () => IsAnimated);
			NextCommand = new RelayCommand(() => NextFrame(false, 1), () => IsAnimated);
			NewEndingTextCommand = new RelayCommand(PickEndingText, () => EndingTextVisible);
			PreviousAnimationCommand = new RelayCommand(() => StepAnimation(-1), () => HasAnimations);
			NextAnimationCommand = new RelayCommand(() => StepAnimation(1), () => HasAnimations);
			PreviousDirectionCommand = new RelayCommand(() => StepDirection(-1), () => HasDirections);
			NextDirectionCommand = new RelayCommand(() => StepDirection(1), () => HasDirections);
		}

		/// <summary>The previous animation (the last one after the first).</summary>
		public ICommand PreviousAnimationCommand { get; }

		/// <summary>The next animation (the first one after the last).</summary>
		public ICommand NextAnimationCommand { get; }

		/// <summary>Goes to the next (or previous) animation, wrapping around.</summary>
		private void StepAnimation(Int32 step)
		{
			Int32 count = _animationNames.Count;
			if (count > 1)
				SelectedAnimationIndex = (((_animationIndex + step) % count) + count) % count;
		}

		/// <summary>The previous direction (the last one after the first).</summary>
		public ICommand PreviousDirectionCommand { get; }

		/// <summary>The next direction (the first one after the last).</summary>
		public ICommand NextDirectionCommand { get; }

		/// <summary>Goes to the next (or previous) direction, round the circle.</summary>
		private void StepDirection(Int32 step)
		{
			if (DirectionCount > 1)
				SelectedDirection = (((_direction + step) % DirectionCount) + DirectionCount) % DirectionCount;
		}

		/// <summary>How many notches of the wheel make one step of magnification (1 to 3): the program gives the choice of the user (3 when it gives none).</summary>
		public Func<Int32>? WheelNotchesSource { get; set; }

		/// <summary>A notch of a wheel, in the units of the mouse messages.</summary>
		private const Int32 WheelNotch = 120;

		/// <summary>What the wheel turned since the last step (a wheel that turns smoothly sends less than a notch at a time).</summary>
		private Int32 _wheelRemainder;

		/// <summary>Takes a turn of the wheel: after enough notches in the same way the magnification changes by one step.</summary>
		public void Wheel(Int32 delta)
		{
			// A turn the other way starts again.
			if (_wheelRemainder != 0 && Math.Sign(_wheelRemainder) != Math.Sign(delta))
				_wheelRemainder = 0;

			_wheelRemainder += delta;
			Int32 needed = Math.Clamp(WheelNotchesSource?.Invoke() ?? 3, 1, 3) * WheelNotch;
			while (Math.Abs(_wheelRemainder) >= needed)
			{
				Int32 step = Math.Sign(_wheelRemainder);
				_wheelRemainder -= step * needed;
				StepZoom(step);
			}
		}

		/// <summary>
		/// One step of magnification more (the wheel of the mouse turned up) or less, among the magnifications of the list. "Fit" is
		/// not one of the steps: from it the wheel goes to 1×.
		/// </summary>
		public void StepZoom(Int32 step)
		{
			if (IsFit)
			{
				ActualSize();
				return;
			}

			List<ZoomOption> steps = ZoomOptions.Where(option => option.Factor > 0).ToList();
			Int32 index = Math.Clamp(steps.IndexOf(_selectedZoom) + step, 0, steps.Count - 1);
			SelectedZoom = steps[index];
		}

		/// <summary>The picture at its real size (100%).</summary>
		public void ActualSize()
		{
			SelectedZoom = ZoomOptions.First(option => option.Factor == 1);
		}

		/// <summary>Picks another text of the endings to show over the picture.</summary>
		public ICommand NewEndingTextCommand { get; }

		public ICommand PlayCommand { get; }

		public ICommand PreviousCommand { get; }

		public ICommand NextCommand { get; }

		public IReadOnlyList<ZoomOption> ZoomOptions { get; }

		public PixelImage? Picture
		{
			get => _picture;
			private set
			{
				if (SetProperty(ref _picture, value))
				{
					OnPropertyChanged(nameof(DisplayWidth));
					OnPropertyChanged(nameof(DisplayHeight));
				}
			}
		}

		public IReadOnlyList<PaletteChoice> PaletteChoices
		{
			get => _paletteChoices;
			private set
			{
				SetProperty(ref _paletteChoices, value);
				OnPropertyChanged(nameof(HasPaletteChoices));
			}
		}

		public Boolean HasPaletteChoices => _paletteChoices.Count > 1;

		public PaletteChoice? SelectedPalette
		{
			get => _selectedPalette;
			set
			{
				if (SetProperty(ref _selectedPalette, value))
					RenderCurrent();
			}
		}

		/// <summary>The animations of a sprite of Fallout Tactics ("Stand", "Walk"...), which can be chosen when it has several.</summary>
		public IReadOnlyList<String> Animations => _animationNames;

		public Boolean HasAnimations => _animationNames.Count > 1;

		/// <summary>The number of the animation shown, from 0.</summary>
		public Int32 SelectedAnimationIndex
		{
			get => _animationIndex;
			set
			{
				if (_sprite != null && value >= 0 && value < _sprite.Sequences.Count && value != _animationIndex)
				{
					SelectSequence(value);
				}
				else if (value < 0)
				{
					// The box gave up its selection (its list was replaced): it gets the animation that is shown back.
					OnPropertyChanged();
				}
			}
		}

		public Int32 DirectionCount => _collection?.Directions ?? _animation?.Directions.Count ?? 0;

		public Boolean HasDirections => DirectionCount > 1;

		/// <summary>The numbers of the directions, from 1.</summary>
		public IReadOnlyList<Int32> Directions => _directions;

		/// <summary>The direction shown, from 0.</summary>
		public Int32 SelectedDirection
		{
			get => _direction;
			set
			{
				if (HasFrames && value >= 0 && value < DirectionCount && value != _direction)
				{
					_direction = value;
					CurrentFrame = 0;
					OnPropertyChanged();
					OnPropertyChanged(nameof(SelectedDirectionNumber));
					RenderCurrent();
				}
				else if (value < 0)
				{
					// The box gave up its selection (its list was replaced): it gets the direction that is shown back.
					OnPropertyChanged();
				}
			}
		}

		/// <summary>The direction shown as its number (from 1): the box of the directions holds these numbers.</summary>
		public Int32 SelectedDirectionNumber
		{
			get => _direction + 1;
			set
			{
				if (value >= 1)
				{
					SelectedDirection = value - 1;
				}
				else
				{
					// The box gave up its selection (its list was replaced): it gets the direction that is shown back.
					OnPropertyChanged();
				}
			}
		}

		public Int32 FrameCount => _frames.Count > 0 ? _frames.Count : _sequence?.Frames.Count ?? _animation?.FramesPerDirection ?? 0;

		private Boolean HasFrames => _animation != null || _collection != null || _frames.Count > 0;

		public Boolean IsAnimated => FrameCount > 1;

		/// <summary>The frame shown, from 0.</summary>
		public Int32 CurrentFrame
		{
			get => _frame;
			set
			{
				if (HasFrames && value >= 0 && value < FrameCount && value != _frame)
				{
					_frame = value;
					OnPropertyChanged();
					RenderCurrent();
				}
			}
		}

		public String FrameLabel => FrameCount > 0 ? $"{_frame + 1} / {FrameCount}" : String.Empty;

		public Boolean IsPlaying
		{
			get => _isPlaying;
			private set => SetProperty(ref _isPlaying, value);
		}

		public ZoomOption SelectedZoom
		{
			get => _selectedZoom;
			set
			{
				// The box that shows the choices gives up its selection when they are replaced: that is not a choice.
				if (value is not null && SetProperty(ref _selectedZoom, value))
				{
					OnPropertyChanged(nameof(IsFit));
					OnPropertyChanged(nameof(DisplayWidth));
					OnPropertyChanged(nameof(DisplayHeight));
				}
			}
		}

		public Boolean IsFit => _selectedZoom.Factor == 0;

		/// <summary>The width of the picture at the chosen magnification.</summary>
		public Double DisplayWidth => (_picture?.Width ?? 0) * ScaleShown;

		public Double DisplayHeight => (_picture?.Height ?? 0) * ScaleShown;

		/// <summary>The magnification of the picture when it is not fitted to the window.</summary>
		private Double ScaleShown => _selectedZoom.Factor > 0 ? _selectedZoom.Factor : 1;

		public String Info
		{
			get => _info;
			private set => SetProperty(ref _info, value);
		}

		/// <summary>The check of a picture that has its own palette: whether the game can use it as an image of the ending (null: not checked).</summary>
		public EndingImageCheck? Ending => _ending;

		public Boolean HasEnding => _ending != null;

		/// <summary>The picture can be an image of the ending: the text of the endings can be shown over it.</summary>
		public Boolean IsEndingUsable => _ending is { IsUsable: true };

		/// <summary>The name of the check ("Ending image"): a tick says that the picture can be one, a cross that it cannot (<see cref="EndingTip"/> says why).</summary>
		public String EndingStatus => _ending == null ? String.Empty : Loc.Get("Str.ViewerEnding");

		/// <summary>Why: what the game needs and what the picture is.</summary>
		public String EndingTip
		{
			get
			{
				return _ending?.Kind switch
				{
					EndingKind.Standard => Loc.Get("Str.ViewerEndingTipYes"),
					EndingKind.Panning => Loc.Get("Str.ViewerEndingTipPan"),
					EndingKind.WrongFolder => Loc.Format("Str.ViewerEndingTipFolder", _ending.Folder),
					EndingKind.WrongSize => Loc.Format("Str.ViewerEndingTipSize", _ending.Width, _ending.Height),
					_ => String.Empty,
				};
			}
		}

		/// <summary>Whether a random text of the endings is shown over the picture (to see how it fits); it only shows on a picture that can be an image of the ending.</summary>
		public Boolean ShowEndingText
		{
			get => _showEndingText;
			set
			{
				if (SetProperty(ref _showEndingText, value))
				{
					if (value && IsEndingUsable)
						PickEndingText();

					OnEndingTextChanged();
				}
			}
		}

		public Boolean EndingTextVisible => _showEndingText && IsEndingUsable && _endingText.Length > 0;

		public String EndingText => _endingText;

		/// <summary>The width the text is wrapped to, in the pixels of the picture.</summary>
		public Double EndingTextWidth => _ending?.TextWidth ?? EndingImages.SlideTextWidth;

		/// <summary>The distance of the text from the left of the picture: centered on the screen of 640 pixels (the left of a wider picture).</summary>
		public Double EndingTextLeft => (EndingImages.ScreenWidth - EndingTextWidth) / 2;

		/// <summary>Shows an animation or a sprite.</summary>
		/// <param name="choices">The palettes it can be shown with; the first one is used.</param>
		/// <param name="ending">The check of the picture as an image of the ending (when it has its own palette).</param>
		/// <param name="endingText">Gives a text of the endings (the parameter tells the death screen from a slide).</param>
		public void ShowAnimation(FrmImage image, IReadOnlyList<PaletteChoice> choices, EndingImageCheck? ending = null, Func<Boolean, String?>? endingText = null)
		{
			Reset();
			_ending = ending;
			_endingTextSource = endingText;
			if (_showEndingText && IsEndingUsable)
				PickEndingText();

			OnEndingTextChanged();
			_animation = image;
			_canvasWidth = image.Directions.SelectMany(direction => direction.Frames).Max(frame => frame.Width);
			_canvasHeight = image.Directions.SelectMany(direction => direction.Frames).Max(frame => frame.Height);

			_paletteChoices = choices;
			_selectedPalette = choices[0];
			OnAnimationChanged();

			Info = Loc.Format("Str.ViewerImageFrm", _canvasWidth, _canvasHeight, image.Directions.Count, image.FramesPerDirection, image.FramesPerSecond);
			RenderCurrent();
		}

		/// <summary>Shows a sprite of Fallout Tactics: its animations, the directions and the frames of the one that is chosen.</summary>
		/// <param name="sequence">The animation shown first.</param>
		/// <param name="collection">The pictures of that animation.</param>
		public void ShowSprite(SprFile file, Int32 sequence, SprCollection collection)
		{
			Reset();
			_sprite = file;
			_animationNames = file.Sequences.Select(item => item.Name).ToList();
			_animationIndex = sequence;
			_sequence = file.Sequences[sequence];
			_collection = collection;
			OnAnimationChanged();
			UpdateSpriteInfo();
			RenderCurrent();
		}

		/// <summary>Shows another animation of the sprite, from its first direction and frame.</summary>
		private void SelectSequence(Int32 index)
		{
			SprSequence sequence = _sprite!.Sequences[index];
			SprCollection collection;
			try
			{
				collection = _sprite.GetCollection(sequence.CollectionIndex);
			}
			catch (InvalidDataException)
			{
				// Its pictures are damaged: the animation that was shown stays.
				OnPropertyChanged(nameof(SelectedAnimationIndex));
				return;
			}

			Stop();
			_animationIndex = index;
			_sequence = sequence;
			_collection = collection;
			_direction = 0;
			_frame = 0;
			OnPropertyChanged(nameof(SelectedAnimationIndex));
			OnAnimationChanged();
			UpdateSpriteInfo();
			RenderCurrent();
		}

		private void UpdateSpriteInfo()
		{
			Info = Loc.Format("Str.ViewerSpr", _collection!.Width, _collection.Height, _animationNames.Count, DirectionCount, FrameCount);
		}

		/// <summary>Shows a picture file (PNG, BMP, JPEG, GIF) that was decoded.</summary>
		public void ShowBitmap(PixelImage bitmap, String? info = null)
		{
			Reset();
			Picture = bitmap;
			Info = info ?? Loc.Format("Str.ViewerImageSize", bitmap.Width, bitmap.Height);
		}

		/// <summary>Shows an animation made of whole pictures (an animated WebP) and starts it.</summary>
		/// <param name="durations">How long each picture stays, in milliseconds.</param>
		public void ShowFrames(IReadOnlyList<PixelImage> frames, IReadOnlyList<Int32> durations, String info, Int32 loopCount = 0)
		{
			Reset();
			_frames = frames;
			_frameDurations = durations;
			_loopCount = loopCount;
			_loopsDone = 0;
			OnAnimationChanged();
			Info = info;
			RenderCurrent();
			if (IsAnimated)
				TogglePlay();
		}

		/// <summary>
		/// The pictures of the animation that is shown (the direction that is shown, for a sprite), each one as a whole picture, and how long
		/// each stays in milliseconds; null when the picture is not an animation.
		/// </summary>
		public (IReadOnlyList<PixelImage> Frames, IReadOnlyList<Int32> Durations, Int32 LoopCount)? GetAnimation()
		{
			if (!IsAnimated)
				return null;

			if (_frames.Count > 0)
				return (_frames, _frameDurations, _loopCount);

			List<PixelImage> pictures = [];
			Int32 duration;
			if (_collection != null && _sequence != null)
			{
				for (Int32 i = 0; i < _sequence.Frames.Count; i++)
				{
					pictures.Add(ImageRenderer.Render(_collection, _collection.GetFrame(_direction, _sequence.Frames[i])));
				}

				duration = 1000 / SpriteFramesPerSecond;
			}
			else if (_animation != null && _selectedPalette != null)
			{
				foreach (FrmFrame frame in _animation.Directions[_direction].Frames)
				{
					pictures.Add(ImageRenderer.Render(frame, _canvasWidth, _canvasHeight, _selectedPalette.Palette));
				}

				duration = 1000 / (_animation.FramesPerSecond > 0 ? Math.Min(_animation.FramesPerSecond, 30) : 10);
			}
			else
			{
				return null;
			}

			return (pictures, pictures.Select(_ => duration).ToList(), 0);
		}

		/// <summary>Shows a full screen picture.</summary>
		public void ShowPicture(RixImage image)
		{
			Reset();
			Picture = ImageRenderer.Render(image);
			Info = Loc.Format("Str.ViewerImageSize", image.Width, image.Height);
		}

		/// <summary>Shows the colors of a palette.</summary>
		public void ShowPalette(Palette palette)
		{
			Reset();
			Picture = ImageRenderer.RenderPalette(palette);
			Info = Loc.Get("Str.ViewerPaletteInfo");
		}

		public void Clear()
		{
			Reset();
			Info = String.Empty;
		}

		public void Stop()
		{
			_timer.Stop();
			IsPlaying = false;
		}

		public void Dispose()
		{
			Stop();
		}

		private void PickEndingText()
		{
			_endingText = (_ending == null ? null : _endingTextSource?.Invoke(_ending.IsDeathScreen)) ?? String.Empty;
			OnEndingTextChanged();
		}

		private void OnEndingTextChanged()
		{
			OnPropertyChanged(nameof(Ending));
			OnPropertyChanged(nameof(HasEnding));
			OnPropertyChanged(nameof(IsEndingUsable));
			OnPropertyChanged(nameof(EndingStatus));
			OnPropertyChanged(nameof(EndingTip));
			OnPropertyChanged(nameof(EndingText));
			OnPropertyChanged(nameof(EndingTextVisible));
			OnPropertyChanged(nameof(EndingTextWidth));
			OnPropertyChanged(nameof(EndingTextLeft));
		}

		private void Reset()
		{
			Stop();
			_ending = null;
			_endingTextSource = null;
			_endingText = String.Empty;
			OnEndingTextChanged();
			_cache.Clear();
			_frames = Array.Empty<PixelImage>();
			_frameDurations = Array.Empty<Int32>();
			_loopCount = 0;
			_loopsDone = 0;
			_animation = null;
			_sprite = null;
			_sequence = null;
			_collection = null;
			_animationNames = Array.Empty<String>();
			_animationIndex = 0;
			_direction = 0;
			_frame = 0;
			_paletteChoices = Array.Empty<PaletteChoice>();
			_selectedPalette = null;
			Picture = null;
			OnAnimationChanged();
		}

		private void OnAnimationChanged()
		{
			// The list is the same object until the picture changes: a box that gets a new list forgets its selection.
			if (_directions.Count != DirectionCount)
				_directions = Enumerable.Range(1, DirectionCount).ToList();
			OnPropertyChanged(nameof(Animations));
			OnPropertyChanged(nameof(HasAnimations));
			OnPropertyChanged(nameof(SelectedAnimationIndex));
			OnPropertyChanged(nameof(PaletteChoices));
			OnPropertyChanged(nameof(HasPaletteChoices));
			OnPropertyChanged(nameof(SelectedPalette));
			OnPropertyChanged(nameof(DirectionCount));
			OnPropertyChanged(nameof(HasDirections));
			OnPropertyChanged(nameof(Directions));
			OnPropertyChanged(nameof(SelectedDirection));
			OnPropertyChanged(nameof(SelectedDirectionNumber));
			OnPropertyChanged(nameof(FrameCount));
			OnPropertyChanged(nameof(IsAnimated));
			OnPropertyChanged(nameof(CurrentFrame));
			OnPropertyChanged(nameof(FrameLabel));
		}

		private void RenderCurrent()
		{
			if (_frames.Count > 0)
			{
				Picture = _frames[_frame];
				// Each picture stays as long as the file says.
				_timer.Interval = TimeSpan.FromMilliseconds(Math.Max(MinFrameMilliseconds, _frameDurations[_frame]));
				OnPropertyChanged(nameof(FrameLabel));
				return;
			}

			if (_collection != null && _sequence != null)
			{
				(Int32, Int32, Int32) spriteKey = (_direction, _frame, _animationIndex);
				if (!_cache.TryGetValue(spriteKey, out PixelImage? picture))
				{
					picture = ImageRenderer.Render(_collection, _collection.GetFrame(_direction, _sequence.Frames[_frame]));
					_cache[spriteKey] = picture;
				}

				Picture = picture;
				OnPropertyChanged(nameof(FrameLabel));
				return;
			}

			if (_animation == null || _selectedPalette == null)
				return;

			Int32 paletteIndex = IndexOfPalette(_selectedPalette);
			(Int32, Int32, Int32) key = (_direction, _frame, paletteIndex);
			if (!_cache.TryGetValue(key, out PixelImage? bitmap))
			{
				FrmFrame frame = _animation.Directions[_direction].Frames[_frame];
				bitmap = ImageRenderer.Render(frame, _canvasWidth, _canvasHeight, _selectedPalette.Palette);
				_cache[key] = bitmap;
			}

			Picture = bitmap;
			OnPropertyChanged(nameof(FrameLabel));
		}

		private Int32 IndexOfPalette(PaletteChoice selected)
		{
			for (Int32 index = 0; index < _paletteChoices.Count; index++)
			{
				if (Equals(_paletteChoices[index], selected))
					return index;
			}

			return -1;
		}

		/// <param name="wrap">True to go back to the first frame after the last one (animation), false to stop at the ends.</param>
		private void NextFrame(Boolean wrap, Int32 step = 1)
		{
			if (!IsAnimated)
				return;

			Int32 next = _frame + step;

			// An animation that has a number of loops stops on its last picture after them.
			if (wrap && _frames.Count > 0 && _loopCount > 0 && next >= FrameCount && ++_loopsDone >= _loopCount)
			{
				Stop();
				return;
			}

			if (wrap || next < 0 || next >= FrameCount)
				next = ((next % FrameCount) + FrameCount) % FrameCount;

			CurrentFrame = next;
		}

		private void TogglePlay()
		{
			if (_isPlaying)
			{
				Stop();
				return;
			}

			if (_frames.Count > 0)
			{
				// Played again after its loops: from its first picture.
				_loopsDone = 0;
				if (_loopCount > 0 && _frame == FrameCount - 1)
					CurrentFrame = 0;

				_timer.Interval = TimeSpan.FromMilliseconds(Math.Max(MinFrameMilliseconds, _frameDurations[_frame]));
			}
			else
			{
				Int32 fps = _collection != null ? SpriteFramesPerSecond : _animation?.FramesPerSecond ?? 0;
				_timer.Interval = TimeSpan.FromMilliseconds(1000.0 / (fps > 0 ? Math.Min(fps, 30) : 10));
			}

			_timer.Start();
			IsPlaying = true;
		}
	}
}