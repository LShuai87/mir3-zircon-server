using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using Client.Controls;
using Client.Envir;
using Client.Models.Combat;
using SlimDX.Direct3D9;

namespace Client.Scenes.Views
{
    /// <summary>A scene-owned shortcut. Pointer capture keeps drag gestures away from world input.</summary>
    public sealed class AutoCombatFloatingButton : DXControl
    {
        private readonly GameScene scene;
        private readonly Bitmap normalArtwork, hoverArtwork;
        private bool combatActive;
        private DateTime flashStarted;
        private int renderedFrame = -1;
        private const int FlashFrameMilliseconds = 450;
        private Point pointerStart, locationStart;
        private bool pointerDown, dragged, clickAllowed, releasing;
        public string Caption { get; private set; } = "自动";
        private const int DragThreshold = 5;

        public AutoCombatFloatingButton(GameScene scene)
        {
            this.scene = scene ?? throw new ArgumentNullException(nameof(scene));
            normalArtwork = LoadArtwork("auto-combat-normal.png");
            hoverArtwork = LoadArtwork("auto-combat-hover.png");
            Size = new Size(40, 40);
            DrawTexture = true;
            Movable = true;
            Sort = true;
            Parent = scene;
            Location = Clamp(new Point(scene.Size.Width - 204, scene.Size.Height - 248));
            scene.SizeChanged += SceneSizeChanged;
            scene.AutoCombat.Changed += RefreshState;
            RefreshState();
        }

        private Point Clamp(Point point) => new Point(
            Math.Max(0, Math.Min(point.X, Math.Max(0, scene.Size.Width - Size.Width))),
            Math.Max(0, Math.Min(point.Y, Math.Max(0, scene.Size.Height - Size.Height))));

        private void SceneSizeChanged(object sender, EventArgs e)
        {
            CancelDrag();
            Location = Clamp(Location);
        }

        public void CancelDrag()
        {
            if (FocusControl == this) FocusControl = null;
            pointerDown = clickAllowed = false;
            TextureValid = false;
        }

        private void RefreshState()
        {
            bool active = scene.AutoCombat.Active;
            bool paused = active && scene.AutoCombat.State == AutoCombatState.Paused;
            string caption = active ? (paused ? "暂停" : "停止") : "自动";
            if (active != combatActive)
            {
                combatActive = active;
                flashStarted = CEnvir.Now;
                TextureValid = false;
            }
            Caption = caption;
            Hint = (active ? "点击关闭自动战斗" : "点击开启自动战斗") + "；按住拖动位置\n" +
                scene.AutoCombat.StatusText + "\n设置：战斗辅助 [A] → 挂机设置";
        }

        public override bool IsMouseOver(Point point)
        {
            if (!base.IsMouseOver(point)) return false;
            int x = point.X - DisplayArea.X - Size.Width / 2;
            int y = point.Y - DisplayArea.Y - Size.Height / 2;
            int radius = Math.Min(Size.Width, Size.Height) / 2 - 1;
            return x * x + y * y <= radius * radius;
        }

        public override void OnMouseDown(MouseEventArgs e)
        {
            if (!IsEnabled || CEnvir.GameUiOperationsBlocked) return;
            clickAllowed = false;
            if (e.Button != MouseButtons.Left) return;
            base.OnMouseDown(e);
            pointerStart = e.Location;
            locationStart = Location;
            pointerDown = clickAllowed = true;
            dragged = false;
            TextureValid = false;
        }

        public override void OnMouseMove(MouseEventArgs e)
        {
            if (pointerDown && FocusControl == this && IsMoving)
            {
                int dx = e.X - pointerStart.X, dy = e.Y - pointerStart.Y;
                if (!dragged && (Math.Abs(dx) >= DragThreshold || Math.Abs(dy) >= DragThreshold))
                    dragged = true;
                if (dragged)
                {
                    clickAllowed = false;
                    Location = Clamp(new Point(locationStart.X + dx, locationStart.Y + dy));
                }
                MouseControl = this;
                return;
            }
            base.OnMouseMove(e);
        }

        public override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            clickAllowed &= pointerDown && !dragged && IsMouseOver(e.Location);
            releasing = true;
            try { base.OnMouseUp(e); }
            finally { releasing = false; pointerDown = false; TextureValid = false; }
        }

        public override void OnLostFocus()
        {
            base.OnLostFocus();
            pointerDown = false;
            if (!releasing) clickAllowed = false;
            TextureValid = false;
        }

        public override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || !clickAllowed || dragged || !IsEnabled ||
                !IsMouseOver(e.Location) || CEnvir.GameUiOperationsBlocked) return;
            // WinForms can deliver Click before MouseUp. Consume once in either event order.
            clickAllowed = false;
            scene.AutoPotionBox.ToggleAutoCombat();
        }

        public override void OnMouseEnter() { base.OnMouseEnter(); TextureValid = false; }
        public override void OnMouseLeave() { base.OnMouseLeave(); TextureValid = false; }

        private static Bitmap LoadArtwork(string name)
        {
            using (var stream = typeof(AutoCombatFloatingButton).Assembly.GetManifestResourceStream("Client.Resources.GameUi." + name))
            using (var image = new Bitmap(stream)) return new Bitmap(image);
        }

        // Alternate artwork, including while hovered, for as long as combat is enabled.
        // Read the client clock during drawing; no independent timer survives the scene.
        private int VisualFrame => pointerDown ? 1 : combatActive
            ? (Math.Max(0L, (long)(CEnvir.Now - flashStarted).TotalMilliseconds) / FlashFrameMilliseconds % 2 == 0 ? 1 : 0)
            : (MouseControl == this ? 1 : 0);

        protected override void DrawControl()
        {
            if (renderedFrame != VisualFrame) TextureValid = false;
            base.DrawControl();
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
            var data = ControlTexture.LockRectangle(0, LockFlags.None);
            try
            {
                using (var bitmap = new Bitmap(Size.Width, Size.Height, data.Pitch, PixelFormat.Format32bppArgb, data.Data.DataPointer))
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(Color.Transparent);
                    renderedFrame = VisualFrame;
                    graphics.DrawImageUnscaled(renderedFrame == 0 ? normalArtwork : hoverArtwork, Point.Empty);
                }
            }
            finally { ControlTexture.UnlockRectangle(0); data.Data.Dispose(); }
            TextureValid = true;
            ExpireTime = CEnvir.Now + Config.CacheDuration;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                scene.SizeChanged -= SceneSizeChanged;
                scene.AutoCombat.Changed -= RefreshState;
                normalArtwork.Dispose();
                hoverArtwork.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
