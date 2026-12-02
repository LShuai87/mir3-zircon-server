using System;
using System.Drawing;
using System.Drawing.Imaging;
using Client.Envir;
using SlimDX.Direct3D9;

namespace Client.Controls
{
    internal class GameUiTextureArt : DXControl
    {
        private readonly DXButton button;
        private Bitmap sheet;
        private readonly int frameWidth, frameHeight;
        private readonly bool cropToSize;
        internal int Frame { get; set; }
        private int renderedState = -1;
        private int State => button == null ? Frame : !button.IsEnabled ? 3 :
            button.Pressed || (button.HasFocus && MouseControl == button && button.CanBePressed) ? 2 :
            MouseControl == button ? 1 : 0;

        internal GameUiTextureArt(DXButton owner, string resource = "inventory-button.png", int frameCount = 4, bool crop = false)
        {
            button = owner;
            cropToSize = crop;
            IsControl = false;
            DrawTexture = true;
            using (var stream = typeof(GameUiTextureArt).Assembly.GetManifestResourceStream("Client.Resources.GameUi." + resource))
            using (var image = new Bitmap(stream)) sheet = new Bitmap(image);
            frameWidth = sheet.Width; frameHeight = sheet.Height / frameCount;
        }

        protected override void DrawControl()
        {
            if (renderedState != State) TextureValid = false;
            if (!TextureValid) CreateTexture();
            float oldOpacity = DXManager.Opacity;
            try
            {
                DXManager.SetOpacity(Opacity);
                // Disabled has its own official frame; avoid applying a second grey tint.
                PresentTexture(ControlTexture, Parent, DisplayArea, Color.White, this);
            }
            finally { DXManager.SetOpacity(oldOpacity); }
            ExpireTime = CEnvir.Now + Config.CacheDuration;
        }

        protected override void CreateTexture()
        {
            if (ControlTexture == null || TextureSize != Size)
            {
                DisposeTexture();
                TextureSize = Size;
                ControlTexture = new Texture(DXManager.Device, Size.Width, Size.Height, 1, Usage.None, Format.A8R8G8B8, Pool.Managed);
                DXManager.ControlList.Add(this);
            }
            var pixels = ControlTexture.LockRectangle(0, LockFlags.Discard);
            try
            {
                using (var target = new Bitmap(Size.Width, Size.Height, pixels.Pitch, PixelFormat.Format32bppArgb, pixels.Data.DataPointer))
                using (var graphics = Graphics.FromImage(target))
                {
                    graphics.Clear(Color.Transparent);
                    renderedState = State;
                    // A partial gauge reveals native pixels without squeezing the full gradient.
                    int sourceWidth = cropToSize ? Math.Min(Size.Width, frameWidth) : frameWidth;
                    int sourceHeight = cropToSize ? Math.Min(Size.Height, frameHeight) : frameHeight;
                    graphics.DrawImage(sheet, new Rectangle(Point.Empty, Size), 0, renderedState * frameHeight,
                        sourceWidth, sourceHeight, GraphicsUnit.Pixel);
                }
            }
            finally { ControlTexture.UnlockRectangle(0); pixels.Data.Dispose(); }
            TextureValid = true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { sheet?.Dispose(); sheet = null; }
            base.Dispose(disposing);
        }
    }

    // The inventory and orb share native 120x6 weight frames, crop and hover readout.
    internal sealed class GameUiWeightFill : GameUiTextureArt
    {
        internal GameUiWeightFill(DXControl track) : base(null, "inventory-weight.png", 2, true)
        {
            Location = new Point(2, 2);
            Visible = false;
            Parent = track;
        }

        internal string UpdateWeight(int current, int maximum)
        {
            decimal fraction = maximum <= 0 ? 0M : Math.Max(0M, Math.Min(1M, (decimal)current / maximum));
            int width = (int)decimal.Floor(Math.Max(0, Parent.Size.Width - 4) * fraction);
            int height = Math.Max(0, Parent.Size.Height - 3);
            bool overweight = current > maximum;
            Size = new Size(width, height);
            Visible = width > 0 && height > 0;
            Frame = overweight ? 1 : 0;
            return $"负重：{current} / {maximum}" + (overweight ? "（超重）" : "");
        }
    }
}
