using System;

using System.Collections.Concurrent;

using System.Windows;

using System.Windows.Controls;

using System.Windows.Input;

using System.Windows.Input.StylusPlugIns;


namespace ChinphaJournal.Controls

{

    public class StylusOnlyDynamicRenderer : DynamicRenderer

    {

        private readonly ConcurrentDictionary<int, byte> _touchDeviceIds;

        public bool AllowTouch { get; set; } = false;


        public StylusOnlyDynamicRenderer(ConcurrentDictionary<int, byte> touchDeviceIds)

        {

            _touchDeviceIds = touchDeviceIds;

        }


        protected override void OnStylusDown(RawStylusInput rawStylusInput)

        {

            if (!AllowTouch && _touchDeviceIds.ContainsKey(rawStylusInput.TabletDeviceId)) return;

            base.OnStylusDown(rawStylusInput);

        }


        protected override void OnStylusMove(RawStylusInput rawStylusInput)

        {

            if (!AllowTouch && _touchDeviceIds.ContainsKey(rawStylusInput.TabletDeviceId)) return;

            base.OnStylusMove(rawStylusInput);

        }


        protected override void OnStylusUp(RawStylusInput rawStylusInput)

        {

            if (!AllowTouch && _touchDeviceIds.ContainsKey(rawStylusInput.TabletDeviceId)) return;

            base.OnStylusUp(rawStylusInput);

        }

    }


    public class JournalInkCanvas : InkCanvas

    {

        private readonly ConcurrentDictionary<int, byte> _touchDeviceIds = new();

        private readonly StylusOnlyDynamicRenderer _renderer;


        private InkCanvasEditingMode _desiredMode = InkCanvasEditingMode.Ink;

        public InkCanvasEditingMode DesiredEditingMode

        {

            get => _desiredMode;

            set

            {

                _desiredMode = value;

                _renderer.AllowTouch = (value == InkCanvasEditingMode.Select);

            }

        }


        public bool AllowMouseDraw { get; set; } = true;

        public event Action<Point>? BarrelSelectStarted;


        public JournalInkCanvas()

        {

            _renderer = new StylusOnlyDynamicRenderer(_touchDeviceIds);

            DynamicRenderer = _renderer;

            EditingModeInverted = InkCanvasEditingMode.EraseByStroke;

            Loaded += (_, _) => RegisterTouchDevices();

        }


        public static bool IsBarrelButtonDown(StylusDevice? device)

        {

            if (device == null) return false;

            foreach (var btn in device.StylusButtons)

            {

                if (btn.StylusButtonState == StylusButtonState.Down &&

                    btn.Guid != StylusPointProperties.TipButton.Id)

                    return true;

            }

            return false;

        }


        public void RegisterTouchDevices()

        {

            foreach (TabletDevice td in Tablet.TabletDevices)

            {

                if (td.Type == TabletDeviceType.Touch)

                    _touchDeviceIds[td.Id] = 1;

            }

        }


        protected override void OnPreviewTouchDown(TouchEventArgs e)

        {

            RegisterTouchDevices();

            // Ở chế độ Chọn -> cho ngón tay tương tác chọn/kéo/phóng to đối tượng; các chế độ khác khóa mực ngón tay

            EditingMode = DesiredEditingMode == InkCanvasEditingMode.Select

                ? InkCanvasEditingMode.Select

                : InkCanvasEditingMode.None;

            base.OnPreviewTouchDown(e);

        }


        protected override void OnPreviewStylusInRange(StylusEventArgs e)

        {

            if (e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Stylus)

            {

                EditingMode = IsBarrelButtonDown(e.StylusDevice) ? InkCanvasEditingMode.Select : DesiredEditingMode;

            }

            else if (e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch)

            {

                _touchDeviceIds[e.StylusDevice.TabletDevice.Id] = 1;

                EditingMode = DesiredEditingMode == InkCanvasEditingMode.Select

                    ? InkCanvasEditingMode.Select

                    : InkCanvasEditingMode.None;

            }

            base.OnPreviewStylusInRange(e);

        }


        protected override void OnPreviewStylusDown(StylusDownEventArgs e)

        {

            if (e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch)

            {

                _touchDeviceIds[e.StylusDevice.TabletDevice.Id] = 1;

                EditingMode = DesiredEditingMode == InkCanvasEditingMode.Select

                    ? InkCanvasEditingMode.Select

                    : InkCanvasEditingMode.None;

                base.OnPreviewStylusDown(e);

                return;

            }


            if (e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Stylus)

            {

                if (IsBarrelButtonDown(e.StylusDevice))

                {

                    EditingMode = InkCanvasEditingMode.Select;

                    BarrelSelectStarted?.Invoke(e.GetPosition(this));

                }

                else

                {

                    EditingMode = DesiredEditingMode;

                }

            }


            base.OnPreviewStylusDown(e);

        }


        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)

        {

            if (e.StylusDevice == null)

            {

                bool canUseMouse = AllowMouseDraw

                                   || DesiredEditingMode == InkCanvasEditingMode.Select

                                   || DesiredEditingMode == InkCanvasEditingMode.EraseByStroke;

                EditingMode = canUseMouse ? DesiredEditingMode : InkCanvasEditingMode.None;

            }

            base.OnPreviewMouseLeftButtonDown(e);

        }

    }

}