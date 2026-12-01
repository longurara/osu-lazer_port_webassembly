using System;
using osu.Framework;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Graphics.UserInterface;
using osu.Framework.Input.Events;
using osuTK;
using osuTK.Graphics;

namespace SampleGame.Web
{
    /// <summary>
    /// Phase 1 spike: a scene of many moving drawables plus text, to check rendering and measure frame rate.
    /// </summary>
    public partial class SpikeGame : Game
    {
        private readonly int count;

        private Container boxes = null!;
        private SpriteText fpsText = null!;
        private Box spinner = null!;
        private Circle follower = null!;
        private SpriteText inputText = null!;

        public SpikeGame(int count, string mapName, string baseUrl)
        {
            this.count = count;
            this.mapName = mapName;
            this.baseUrl = baseUrl;
        }

        [BackgroundDependencyLoader]
        private void load()
        {
            var rng = new Random(1234);

            Children = new Drawable[]
            {
                new Box
                {
                    RelativeSizeAxes = Axes.Both,
                    Colour = new Color4(20, 20, 30, 255),
                },
                boxes = new Container
                {
                    RelativeSizeAxes = Axes.Both,
                },
                spinner = new Box
                {
                    Anchor = Anchor.Centre,
                    Origin = Anchor.Centre,
                    Size = new Vector2(200),
                    Colour = Color4.HotPink,
                },
                new BasicTextBox
                {
                    Anchor = Anchor.BottomCentre,
                    Origin = Anchor.BottomCentre,
                    Y = -40,
                    Size = new Vector2(500, 40),
                    PlaceholderText = "type here",
                },
                createAudioText(),
                inputText = new SpriteText
                {
                    Anchor = Anchor.TopRight,
                    Origin = Anchor.TopRight,
                    Margin = new MarginPadding(10),
                    Font = FontUsage.Default.With(size: 24),
                    Text = "input: -",
                },
                follower = new Circle
                {
                    Size = new Vector2(30),
                    Origin = Anchor.Centre,
                    Colour = Color4.Yellow,
                },
                new Container
                {
                    AutoSizeAxes = Axes.Both,
                    Padding = new MarginPadding(10),
                    Children = new Drawable[]
                    {
                        new Box
                        {
                            RelativeSizeAxes = Axes.Both,
                            Colour = Color4.Black,
                            Alpha = 0.6f,
                        },
                        fpsText = new SpriteText
                        {
                            Font = FontUsage.Default.With(size: 28),
                            Text = "osu!framework on WebAssembly",
                        },
                    },
                },
            };

            for (int i = 0; i < count; i++)
            {
                boxes.Add(new Box
                {
                    RelativePositionAxes = Axes.Both,
                    Position = new Vector2((float)rng.NextDouble(), (float)rng.NextDouble()),
                    Size = new Vector2(8 + (float)rng.NextDouble() * 24),
                    Origin = Anchor.Centre,
                    Colour = new Color4((float)rng.NextDouble(), (float)rng.NextDouble(), 1f, 0.8f),
                    Rotation = (float)rng.NextDouble() * 360,
                });
            }
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            spinner.Spin(2000, RotationDirection.Clockwise);

            foreach (var b in boxes)
                b.Spin(1000 + b.Position.X * 3000, RotationDirection.Counterclockwise);
        }

        protected override bool OnMouseMove(MouseMoveEvent e)
        {
            follower.Position = e.MousePosition;
            return base.OnMouseMove(e);
        }

        protected override bool OnMouseDown(MouseDownEvent e)
        {
            follower.Colour = e.Button == osuTK.Input.MouseButton.Left ? Color4.Lime : Color4.Cyan;
            follower.ScaleTo(1.5f, 100);
            inputText.Text = $"input: mouse {e.Button} down";
            return true;
        }

        protected override void OnMouseUp(MouseUpEvent e)
        {
            follower.Colour = Color4.Yellow;
            follower.ScaleTo(1f, 100);
            base.OnMouseUp(e);
        }

        protected override bool OnScroll(ScrollEvent e)
        {
            inputText.Text = $"input: scroll {e.ScrollDelta.Y:0.##}";
            return base.OnScroll(e);
        }

        protected override bool OnKeyDown(KeyDownEvent e)
        {
            inputText.Text = $"input: key {e.Key}";

            if (handleAudioKey(e))
                return true;

            return base.OnKeyDown(e);
        }

        private double lastTextUpdate;

        protected override void Update()
        {
            base.Update();

            updateAudioText();

            if (Time.Current - lastTextUpdate > 500)
            {
                lastTextUpdate = Time.Current;
                fpsText.Text = $"osu!framework on WebAssembly | {count} boxes | {Clock.FramesPerSecond:0} fps | {Clock.ElapsedFrameTime:0.0} ms";
            }
        }
    }
}
