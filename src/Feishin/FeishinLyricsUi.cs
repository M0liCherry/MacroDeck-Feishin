using MacroDeck.Sdk.Ui;
using MacroDeck.Ui.Components;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Model.Events;
using MacroDeck.Ui.Model.Nodes;
using MacroDeck.Ui.Model.Patches;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;
using MacroDeck.Ui.Widgets;

namespace Feishin;

/// <summary>The lyric lines and the two animation knobs every lyrics tile shares.</summary>
internal sealed class LyricsModel
{
	public UiState<string> Previous { get; } = new(string.Empty);

	public UiState<string> Current { get; } = new(string.Empty);

	public UiState<string> Next { get; } = new(string.Empty);

	/// <summary>Vertical slide, as a fraction of the tile height: 0 is home.</summary>
	public UiState<double> Slide { get; } = new(0);

	/// <summary>Fade, 0 invisible to 1 opaque.</summary>
	public UiState<double> Fade { get; } = new(1);
}

/// <summary>Builds the three-line lyrics tile from <see cref="LyricsModel"/>.</summary>
internal static class LyricsView
{
	public static UiElement Build(UiSurface surface, LyricsModel model)
	{
		var stack = new UiStack
		{
			Key = "lyrics",
			Direction = "vertical",
			Justify = "space-between",
			Gap = 0.012,
			Padding = UiWidgetSafeArea.For(surface),
			Children =
			[
				new UiTextRun
				{
					Key = "previous",
					Text = UiText.From(() => model.Previous.Value),
					Size = UiLength.OfBasis(0.085, 0.05),
					Color = "#6b7686",
					Align = "center",
					MaxLines = 2,
					Wrap = true
				},
				new UiTextRun
				{
					Key = "current",
					Text = UiText.From(() => model.Current.Value),
					Size = UiLength.OfBasis(0.17, 0.085),
					Color = "#ffffff",
					Align = "center",
					MaxLines = 3,
					Wrap = true
				},
				new UiTextRun
				{
					Key = "next",
					Text = UiText.From(() => model.Next.Value),
					Size = UiLength.OfBasis(0.085, 0.05),
					Color = "#8b97a8",
					Align = "center",
					MaxLines = 2,
					Wrap = true
				}
			]
		};

		return new UiModifier
		{
			Key = "lyrics-fade",
			Opacity = UiValue.From(() => model.Fade.Value),
			Child = new UiTransform
			{
				Key = "lyrics-slide",
				OffsetY = UiValue.From(() => model.Slide.Value),
				Children = [stack]
			}
		};
	}
}

/// <summary>The adapter between a <see cref="UiView"/> and the host's session contract.</summary>
internal sealed class ViewSession : IUiSession
{
	private readonly UiView _view;

	public ViewSession(UiView view)
	{
		_view = view;
		_view.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
		_view.HandlerFaulted += (_, fault) =>
			Faulted?.Invoke(this, new UiSessionFaultedEventArgs(fault.Exception.Message, fault.Exception));
	}

	public event EventHandler? Changed;

	public event EventHandler<UiSessionFaultedEventArgs>? Faulted;

	public UiTree BuildTree() => _view.Tree;

	public IReadOnlyList<UiPatch> DrainPatches() => _view.DrainPatches();

	public void Dispatch(UiEvent uiEvent) => _view.Dispatch(uiEvent);

	public ValueTask DisposeAsync()
	{
		_view.Dispose();
		return ValueTask.CompletedTask;
	}
}