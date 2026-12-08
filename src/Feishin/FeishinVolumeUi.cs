using MacroDeck.Ui.Components;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Model.Resources;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;
using MacroDeck.Ui.Widgets;

namespace Feishin;

/// <summary>The single level the volume tile draws, as a fraction of the full range.</summary>
internal sealed class VolumeModel
{
	public UiState<double> Level { get; } = new(0);
}

/// <summary>
/// A thick, AOSP-style volume bar: a full-width white pill with the speaker enclosed at its left and the
/// reading spelled out beneath it. Pointer positions from the bar itself drive the level, so the tile needs
/// no second control and no knob of its own - the filled edge is the handle.
/// </summary>
internal static class VolumeView
{
	private const string Accent = "#ffffff";
	private const string Readout = "#c6cedb";

	// Dark enough to read on the white fill, light enough to stay visible on the empty track at low levels.
	private const string IconTint = "#5b6270";

	// The bar is a 2x1 tile, so one basis unit is its height and it is about two units wide. The speaker
	// is sized in basis units, and its position is a fraction of the bar's width.
	private const double BarThickness = 0.34;
	private const double IconSize = 0.17;
	private const double IconCenter = -0.44;

	// The fill is clipped to the track capsule, so even a 1% sliver keeps the track's rounded ends
	// instead of collapsing into a lens on small phone keys. No minimum width - the value stays proportional.

	public static UiElement Build(UiSurface surface, VolumeModel model, Action<double> onLevel, UiResource? icon)
	{
		// The bar's width in basis units, learned from the first pointer and reused for the rest of the drag.
		double width = 0;
		var lastSent = -1;

		double? LevelAt(double x)
		{
			return width <= 0 ? null : Math.Clamp(x / width, 0, 1);
		}

		void Apply(double level)
		{
			model.Level.Set(level);

			var percent = (int)Math.Round(level * 100);
			if (percent == lastSent)
			{
				return;
			}

			lastSent = percent;
			onLevel(level);
		}

		var events = new[]
		{
			UiEventHandler.On(UiComponentEvents.PointerDown, data =>
			{
				if (!data.TryGetPointerDown(out var down))
				{
					return;
				}

				width = down.Width;

				if (LevelAt(down.Sample.X) is { } level)
				{
					Apply(level);
				}
			}),
			UiEventHandler.On(UiComponentEvents.PointerMove, data =>
			{
				if (!data.TryGetPointerSamples(out var samples) || samples.Count == 0)
				{
					return;
				}

				if (LevelAt(samples[^1].X) is { } level)
				{
					Apply(level);
				}
			}),
			UiEventHandler.On(UiComponentEvents.PointerUp, data =>
			{
				if (!data.TryGetPointerUp(out var up) || up.Cancelled)
				{
					return;
				}

				if (LevelAt(up.Sample.X) is { } level)
				{
					Apply(level);
				}
			})
		};

		var bar = new List<UiElement>
		{
			new UiRangeBar
			{
				Key = "track",
				Thickness = BarThickness,
				Start = 0,
				End = UiValue.From(() => model.Level.Value),
				StartColor = UiValue.Of(Accent),
				EndColor = UiValue.Of(Accent)
			}
		};

		if (icon is not null)
		{
			bar.Add(new UiTransform
			{
				Key = "speakerShift",
				OffsetX = IconCenter,
				Children =
				[
					new UiImage
					{
						Key = "speaker",
						Size = IconSize,
						Source = UiValue.Of(icon),
						Tint = UiValue.Of(IconTint)
					}
				]
			});
		}

		return new UiStack
		{
			Key = "volume",
			Direction = "vertical",
			Justify = "center",
			Gap = 0.02,
			Padding = UiWidgetSafeArea.For(surface),
			Children =
			[
				new UiLayer
				{
					Key = "bar",
					MainSize = BarThickness,
					Events = events,
					Children = bar
				},
				new UiStack
				{
					Key = "readout",
					Direction = "horizontal",
					Align = "center",
					Justify = "center",
					Children =
					[
						new UiTextRun
						{
							Key = "value",
							Text = UiText.From(() => $"Volume Level: {Math.Round(model.Level.Value * 100)}%"),
							Size = 0.11,
							Weight = UiComponentTextWeights.Medium,
							Color = UiValue.Of(Readout),
							Align = "center"
						}
					]
				}
			]
		};
	}
}
