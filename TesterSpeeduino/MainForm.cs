using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace TesterSpeeduino
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // Opcjonalny parametr: port do połączenia od razu, np. "COM5".
            Application.Run(new MainForm(args.Length > 0 ? args[0] : null));
        }
    }

    /// <summary>
    /// Własne skalowanie do DPI ekranu: AutoScale w .NET Framework skaluje etykiety
    /// i pola liczbowe tego okna dwukrotnie.
    /// </summary>
    internal static class Dpi
    {
        private static readonly float Factor = ReadFactor();

        private static float ReadFactor()
        {
            using (Graphics graphics = Graphics.FromHwnd(IntPtr.Zero))
            {
                return graphics.DpiX / 96F;
            }
        }

        public static int Px(int value)
        {
            return (int)Math.Round(value * Factor);
        }

        public static Size Size(int width, int height)
        {
            return new Size(Px(width), Px(height));
        }

        public static Padding Pad(int all)
        {
            return new Padding(Px(all));
        }

        public static Padding Pad(int left, int top, int right, int bottom)
        {
            return new Padding(Px(left), Px(top), Px(right), Px(bottom));
        }
    }

    internal sealed class PortItem
    {
        public string Port;
        public string Description;

        public override string ToString()
        {
            return Description;
        }
    }

    /// <summary>Jeden wiersz tabeli: suwak, wartość, napięcie, usterka, potencjometr.</summary>
    internal sealed class ChannelRow
    {
        private const int HoldAfterEditMs = 600;

        public readonly int Index;
        public readonly ChannelSpec Spec;
        public readonly TrackBar Slider = new TrackBar();
        public readonly NumericUpDown Number = new NumericUpDown();
        public readonly Label Volts = new Label();
        public readonly ComboBox Fault;
        public readonly CheckBox Pot = new CheckBox();

        private readonly Action<string, string> send;
        private readonly Stopwatch sinceEdit = new Stopwatch();
        private string shownText = "";
        private bool updating;

        public ChannelRow(int index, Action<string, string> send)
        {
            Index = index;
            Spec = ChannelSpec.All[index];
            this.send = send;

            Slider.Name = "slider_" + Spec.Key;
            Slider.AutoSize = false;
            Slider.Height = Dpi.Px(26);
            Slider.TickStyle = TickStyle.None;
            Slider.Dock = DockStyle.Fill;
            Slider.Minimum = 0;
            Slider.Maximum = (int)((Spec.Max - Spec.Min) / SliderUnit);
            Slider.SmallChange = Math.Max(1, (int)(Spec.Step / SliderUnit));
            Slider.LargeChange = Slider.SmallChange * 5;
            Slider.Scroll += (sender, args) => SetFromUser(Spec.Min + Slider.Value * SliderUnit);

            Number.Name = "number_" + Spec.Key;
            Number.Minimum = Spec.Min;
            Number.Maximum = Spec.Max;
            Number.Increment = Spec.Step;
            Number.DecimalPlaces = Spec.Decimals;
            Number.TextAlign = HorizontalAlignment.Right;
            Number.Dock = DockStyle.Fill;
            Number.ValueChanged += (sender, args) =>
            {
                if (!updating)
                {
                    SetFromUser(Number.Value);
                }
            };

            Volts.Name = "volts_" + Spec.Key;
            Volts.Dock = DockStyle.Fill;
            Volts.TextAlign = ContentAlignment.MiddleRight;

            Pot.Name = "pot_" + Spec.Key;
            Pot.AccessibleName = "Potencjometr " + Spec.Title;
            Pot.Anchor = AnchorStyles.None;
            Pot.AutoSize = true;
            Pot.Click += (sender, args) =>
            {
                sinceEdit.Restart();
                send("pot " + Spec.Key + (Pot.Checked ? " 1" : " 0"), Spec.Key);
            };

            if (Spec.Analog)
            {
                Fault = new ComboBox();
                Fault.Name = "fault_" + Spec.Key;
                Fault.DropDownStyle = ComboBoxStyle.DropDownList;
                Fault.Dock = DockStyle.Fill;
                Fault.Items.AddRange(new object[] { "Sprawny", "Zwarcie (0 V)", "Przerwa (5 V)" });
                Fault.SelectedIndex = 0;
                Fault.SelectionChangeCommitted += (sender, args) => SendFault();
            }
        }

        private decimal SliderUnit
        {
            get { return Spec.Decimals == 0 ? 1m : Spec.Decimals == 1 ? 0.1m : 0.01m; }
        }

        private void SendFault()
        {
            sinceEdit.Restart();
            if (Fault.SelectedIndex == 0)
            {
                SetFromUser(Number.Value);
            }
            else
            {
                send("v " + Spec.Key + (Fault.SelectedIndex == 1 ? " 0" : " 5"), Spec.Key);
            }
        }

        private void SetFromUser(decimal value)
        {
            sinceEdit.Restart();
            ShowValue(value);
            send(Spec.Key + " " + value.ToString(CultureInfo.InvariantCulture), Spec.Key);
        }

        private void ShowValue(decimal value)
        {
            updating = true;
            value = Math.Min(Spec.Max, Math.Max(Spec.Min, value));
            Number.Value = Math.Round(value, Spec.Decimals);
            Slider.Value = Math.Min(Slider.Maximum, (int)Math.Round((value - Spec.Min) / SliderUnit));
            shownText = Number.Text;
            updating = false;
        }

        public void ApplyState(TesterState state, bool commandPending)
        {
            int bit = 1 << Index;
            bool overridden = (state.OverrideMask & bit) != 0;
            if (Spec.Analog)
            {
                bool clipped = (state.ClippedMask & bit) != 0;
                Volts.Text = state.Volts[Index].ToString("0.00", CultureInfo.CurrentCulture) + (clipped ? " V !" : " V");
                Volts.ForeColor = clipped || overridden ? Color.Firebrick : SystemColors.ControlText;
            }

            // Nie cofaj suwaka, którym użytkownik właśnie rusza.
            bool held = commandPending || Slider.Capture || IsTyping()
                || sinceEdit.IsRunning && sinceEdit.ElapsedMilliseconds < HoldAfterEditMs;
            if (held)
            {
                return;
            }
            ShowValue((decimal)state.Values[Index]);
            Pot.Checked = (state.PotMask & bit) != 0;
            if (Fault != null && !Fault.DroppedDown)
            {
                Fault.SelectedIndex = !overridden ? 0 : state.Volts[Index] < 2.5 ? 1 : 2;
            }
        }

        // Odczyt Number.Value zatwierdziłby niedokończony wpis, dlatego porównujemy tekst.
        private bool IsTyping()
        {
            return Number.ContainsFocus && Number.Text != shownText;
        }
    }

    internal sealed class MainForm : Form
    {
        private static readonly string[] SwitchKeys = { "sprzeglo", "klima", "n2o", "zapas" };
        private static readonly string[] SwitchTitles = { "Sprzęgło / launch", "Klimatyzacja", "N2O", "Zapas" };
        private static readonly string[] CamTitles =
        {
            "brak", "1 ząb (Single tooth cam)", "4-1", "półksiężyc (Poll level)"
        };

        private static readonly string[] CamShortTitles = { "brak", "1 ząb", "4-1", "półksiężyc" };

        // Nazwa, zęby, brakujące, wałek, koło na wałku.
        private static readonly object[][] WheelPresets =
        {
            new object[] { "36-1 + wałek", 36, 1, 1, false },
            new object[] { "36-1 bez wałka", 36, 1, 0, false },
            new object[] { "60-2 + wałek", 60, 2, 1, false },
            new object[] { "60-2 bez wałka", 60, 2, 0, false },
            new object[] { "60-2 + półksiężyc", 60, 2, 3, false },
            new object[] { "36-1 + wałek 4-1", 36, 1, 2, false },
            new object[] { "24-1 na wałku", 24, 1, 0, true },
            new object[] { "Rozdzielacz, 4 cyl.", 2, 0, 0, false },
            new object[] { "Rozdzielacz, 6 cyl.", 3, 0, 0, false },
            new object[] { "Rozdzielacz, 8 cyl.", 4, 0, 0, false },
        };

        private readonly List<ChannelRow> rows = new List<ChannelRow>();
        private readonly List<CheckBox> switches = new List<CheckBox>();
        private readonly List<Control> deviceControls = new List<Control>();
        private readonly System.Windows.Forms.Timer portTimer = new System.Windows.Forms.Timer();

        private readonly ComboBox portBox = new ComboBox();
        private readonly Button connectButton = new Button();
        private readonly Label statusLabel = new Label();
        private readonly Label rpmLabel = new Label();
        private readonly Button stopButton = new Button();
        private readonly CheckBox demoButton = new CheckBox();
        private readonly ComboBox presetBox = new ComboBox();
        private readonly NumericUpDown teethBox = new NumericUpDown();
        private readonly NumericUpDown missingBox = new NumericUpDown();
        private readonly ComboBox camBox = new ComboBox();
        private readonly CheckBox onCamBox = new CheckBox();
        private readonly CheckBox invertBox = new CheckBox();
        private readonly Label wheelLabel = new Label();
        private readonly NumericUpDown dropBox = new NumericUpDown();
        private readonly ComboBox sweepChannel = new ComboBox();
        private readonly NumericUpDown sweepFrom = new NumericUpDown();
        private readonly NumericUpDown sweepTo = new NumericUpDown();
        private readonly NumericUpDown sweepTime = new NumericUpDown();
        private readonly NumericUpDown vccBox = new NumericUpDown();
        private readonly NumericUpDown ecuBox = new NumericUpDown();
        private readonly NumericUpDown ntcBox = new NumericUpDown();
        private readonly TextBox logBox = new TextBox();
        private readonly TextBox commandBox = new TextBox();
        private readonly ToolTip toolTip = new ToolTip();

        private TesterClient client;
        private TesterState lastState;
        private bool online;
        private bool acceptEdits;
        private bool settingsLoaded;
        private string knownPorts = "";
        private readonly string autoConnect;

        public MainForm(string autoConnect)
        {
            this.autoConnect = autoConnect;
            SuspendLayout();
            Text = "Tester Speeduino";
            Name = "MainForm";
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Segoe UI", 9F);
            ClientSize = Dpi.Size(1160, 648);
            MinimumSize = Dpi.Size(1110, 480);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.Padding = Dpi.Pad(8);
            root.ColumnCount = 2;
            root.RowCount = 3;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi.Px(330)));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi.Px(56)));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi.Px(90)));
            Controls.Add(root);

            Control top = BuildTopBar();
            root.Controls.Add(top, 0, 0);
            root.SetColumnSpan(top, 2);
            root.Controls.Add(BuildChannels(), 0, 1);
            root.Controls.Add(BuildSidePanel(), 1, 1);
            Control terminal = BuildTerminal();
            root.Controls.Add(terminal, 0, 2);
            root.SetColumnSpan(terminal, 2);
            ResumeLayout(true);

            SetOnline(false);
            SetStatus("Niepołączony", Color.DimGray);

            portTimer.Interval = 1500;
            portTimer.Tick += (sender, args) => RefreshPorts();
            KeyDown += (sender, args) =>
            {
                if (args.KeyCode == Keys.Escape && online)
                {
                    client.SendStop();
                    args.Handled = true;
                }
            };
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Rectangle area = Screen.FromControl(this).WorkingArea;
            if (Width > area.Width || Height > area.Height)
            {
                MinimumSize = System.Drawing.Size.Empty;
                Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
                Location = area.Location;
            }
            acceptEdits = true;
            RefreshPorts();
            portTimer.Start();
            if (autoConnect != null)
            {
                portBox.SelectedIndex = -1;
                portBox.Text = autoConnect;
                Connect(autoConnect);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            bool running = online && lastState != null
                && (lastState.ActualRpm > 0 || lastState.Demo || (lastState.SweepMask & 1) != 0);
            if (running && e.CloseReason == CloseReason.UserClosing)
            {
                DialogResult answer = MessageBox.Show(this,
                    "Tester nadal generuje obroty. Zatrzymać je przed zamknięciem programu?",
                    Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (answer == DialogResult.Cancel)
                {
                    e.Cancel = true;
                    return;
                }
                if (answer == DialogResult.Yes && client != null)
                {
                    client.SendStop();
                    client.WaitUntilIdle(2500);
                }
            }
            portTimer.Stop();
            if (client != null)
            {
                client.Dispose();
            }
            base.OnFormClosing(e);
        }

        // ------------------------------------------------------------ budowa okna

        private Control BuildTopBar()
        {
            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Fill;
            bar.WrapContents = false;
            bar.Margin = Dpi.Pad(0);

            portBox.Name = "portBox";
            portBox.Width = Dpi.Px(200);
            portBox.Margin = Dpi.Pad(3, 12, 3, 3);
            connectButton.Name = "connectButton";
            connectButton.Text = "Połącz";
            connectButton.Size = Dpi.Size(84, 27);
            connectButton.Margin = Dpi.Pad(3, 10, 3, 3);
            connectButton.Click += (sender, args) =>
            {
                if (client == null)
                {
                    Connect(SelectedPort());
                }
                else
                {
                    Disconnect("Niepołączony", Color.DimGray);
                }
            };

            statusLabel.Name = "statusLabel";
            statusLabel.AutoSize = false;
            statusLabel.Size = Dpi.Size(260, 42);
            statusLabel.Margin = Dpi.Pad(6, 3, 3, 3);
            statusLabel.TextAlign = ContentAlignment.MiddleLeft;

            rpmLabel.Name = "rpmLabel";
            rpmLabel.AutoSize = false;
            rpmLabel.Size = Dpi.Size(170, 42);
            rpmLabel.Margin = Dpi.Pad(3, 3, 3, 3);
            rpmLabel.Font = new Font("Segoe UI Semibold", 16F);
            rpmLabel.TextAlign = ContentAlignment.MiddleRight;
            rpmLabel.Text = "– obr/min";

            stopButton.Name = "stopButton";
            stopButton.Text = "STOP (Esc)";
            stopButton.Size = Dpi.Size(112, 42);
            stopButton.Margin = Dpi.Pad(12, 3, 3, 3);
            stopButton.Font = new Font("Segoe UI Semibold", 11F);
            stopButton.BackColor = Color.FromArgb(200, 40, 40);
            stopButton.ForeColor = Color.White;
            stopButton.FlatStyle = FlatStyle.Flat;
            stopButton.Click += (sender, args) => client.SendStop();
            toolTip.SetToolTip(stopButton, "Natychmiast zatrzymuje obroty, demo i przemiatanie obrotów.");

            demoButton.Name = "demoButton";
            demoButton.Text = "Demo jazdy";
            demoButton.Appearance = Appearance.Button;
            demoButton.TextAlign = ContentAlignment.MiddleCenter;
            demoButton.Size = Dpi.Size(100, 42);
            demoButton.Margin = Dpi.Pad(6, 3, 3, 3);
            demoButton.Click += (sender, args) => Send("demo " + Bit(demoButton.Checked), "demo");
            toolTip.SetToolTip(demoButton, "Pętla 60 s: rozruch, wolne obroty, przyspieszanie, hamowanie, zgaszenie.");

            Button fileButton = new Button();
            fileButton.Name = "fileButton";
            fileButton.Text = "Ustawienia ▾";
            fileButton.Size = Dpi.Size(110, 42);
            fileButton.Margin = Dpi.Pad(6, 3, 3, 3);
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("Zapisz w pamięci testera", null, (sender, args) => SaveToTester());
            menu.Items.Add("Wczytaj z pamięci testera", null, (sender, args) => Reload("load"));
            menu.Items.Add("Przywróć domyślne", null, (sender, args) => Reload("def"));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Zapisz profil do pliku…", null, (sender, args) => SaveProfile());
            menu.Items.Add("Wczytaj profil z pliku…", null, (sender, args) => LoadProfile());
            fileButton.Click += (sender, args) => menu.Show(fileButton, 0, fileButton.Height);

            bar.Controls.AddRange(new Control[]
            {
                portBox, connectButton, statusLabel, rpmLabel, stopButton, demoButton, fileButton
            });
            deviceControls.AddRange(new Control[] { stopButton, demoButton, fileButton });
            return bar;
        }

        private Control BuildChannels()
        {
            GroupBox group = NewGroup("Sygnały");
            group.Dock = DockStyle.Fill;
            TableLayoutPanel table = new TableLayoutPanel();
            table.Dock = DockStyle.Fill;
            table.AutoScroll = true;
            table.ColumnCount = 7;
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi.Px(140)));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi.Px(80)));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi.Px(58)));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi.Px(62)));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi.Px(118)));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi.Px(48)));

            table.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi.Px(22)));
            AddHeader(table, "Wyjście", 4);
            AddHeader(table, "Czujnik", 5);
            AddHeader(table, "Pot.", 6);

            for (int index = 0; index < ChannelSpec.All.Length; index++)
            {
                ChannelRow row = new ChannelRow(index, Send);
                rows.Add(row);
                int line = index + 1;
                table.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi.Px(29)));
                table.Controls.Add(NewLabel(row.Spec.Title), 0, line);
                table.Controls.Add(row.Slider, 1, line);
                table.Controls.Add(row.Number, 2, line);
                table.Controls.Add(NewLabel(row.Spec.Unit), 3, line);
                table.Controls.Add(row.Volts, 4, line);
                if (row.Fault != null)
                {
                    table.Controls.Add(row.Fault, 5, line);
                    toolTip.SetToolTip(row.Fault, "Symulacja uszkodzonego czujnika lub przewodu.");
                }
                table.Controls.Add(row.Pot, 6, line);
                toolTip.SetToolTip(row.Pot, "Steruj potencjometrem na wejściu A" + index + " testera.");
            }
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            table.RowCount = ChannelSpec.All.Length + 2;
            group.Controls.Add(table);
            deviceControls.Add(table);
            return group;
        }

        private Control BuildSidePanel()
        {
            FlowLayoutPanel side = new FlowLayoutPanel();
            side.Dock = DockStyle.Fill;
            side.FlowDirection = FlowDirection.TopDown;
            side.WrapContents = false;
            side.AutoScroll = true;
            side.Margin = Dpi.Pad(6, 0, 0, 0);
            side.Controls.Add(BuildWheelGroup());
            side.Controls.Add(BuildSwitchGroup());
            side.Controls.Add(BuildSweepGroup());
            side.Controls.Add(BuildCalibrationGroup());
            deviceControls.Add(side);
            return side;
        }

        private Control BuildWheelGroup()
        {
            GroupBox group = NewGroup("Koło zębate i wałek");
            group.Size = Dpi.Size(302, 190);
            presetBox.Name = "presetBox";
            presetBox.DropDownStyle = ComboBoxStyle.DropDownList;
            foreach (object[] preset in WheelPresets)
            {
                presetBox.Items.Add(preset[0]);
            }
            presetBox.SelectionChangeCommitted += (sender, args) => ApplyPreset();
            Place(group, NewLabel("Gotowe"), 10, 20, 60);
            Place(group, presetBox, 72, 20, 220);

            SetupNumber(teethBox, "teethBox", 1, 255, 36, 1, 0);
            SetupNumber(missingBox, "missingBox", 0, 20, 1, 1, 0);
            Place(group, NewLabel("Zęby"), 10, 48, 60);
            Place(group, teethBox, 72, 48, 60);
            Place(group, NewLabel("Brakuje"), 150, 48, 60);
            Place(group, missingBox, 232, 48, 60);

            camBox.Name = "camBox";
            camBox.DropDownStyle = ComboBoxStyle.DropDownList;
            camBox.Items.AddRange(CamTitles);
            camBox.SelectedIndex = 1;
            Place(group, NewLabel("Wałek"), 10, 76, 60);
            Place(group, camBox, 72, 76, 220);

            onCamBox.Name = "onCamBox";
            onCamBox.Text = "Koło na wałku";
            Place(group, onCamBox, 12, 104, 110);
            Button applyWheel = NewButton("applyWheel", "Zastosuj koło");
            applyWheel.Click += (sender, args) => SendWheel();
            Place(group, applyWheel, 182, 102, 110);
            invertBox.Name = "invertBox";
            invertBox.Text = "Odwrócone";
            invertBox.Click += (sender, args) => Send("inv " + Bit(invertBox.Checked), "inv");
            Place(group, invertBox, 12, 134, 100);

            SetupNumber(dropBox, "dropBox", 1, 100, 1, 1, 0);
            Place(group, dropBox, 132, 134, 46);
            Button dropButton = NewButton("dropButton", "Zgub zęby");
            dropButton.Click += (sender, args) => Send("ubytek " + Plain(dropBox.Value), null);
            toolTip.SetToolTip(dropButton, "Pomija podaną liczbę zębów. Test utraty synchronizacji.");
            Place(group, dropButton, 182, 132, 110);

            wheelLabel.Name = "wheelLabel";
            wheelLabel.TextAlign = ContentAlignment.MiddleLeft;
            Place(group, wheelLabel, 10, 164, 285);
            return group;
        }

        private Control BuildSwitchGroup()
        {
            GroupBox group = NewGroup("Styki (zwarcie do masy)");
            group.Size = Dpi.Size(302, 70);
            for (int index = 0; index < SwitchKeys.Length; index++)
            {
                CheckBox box = new CheckBox();
                string key = SwitchKeys[index];
                box.Name = "switch_" + key;
                box.Text = SwitchTitles[index];
                box.Click += (sender, args) => Send(key + " " + Bit(box.Checked), key);
                switches.Add(box);
                Place(group, box, 12 + 145 * (index % 2), 20 + 24 * (index / 2), 135);
            }
            return group;
        }

        private Control BuildSweepGroup()
        {
            GroupBox group = NewGroup("Przemiatanie tam i z powrotem");
            group.Size = Dpi.Size(302, 107);
            sweepChannel.Name = "sweepChannel";
            sweepChannel.DropDownStyle = ComboBoxStyle.DropDownList;
            foreach (ChannelSpec spec in ChannelSpec.All)
            {
                sweepChannel.Items.Add(spec.Title);
            }
            SetupNumber(sweepFrom, "sweepFrom", 0, 12000, 800, 1, 0);
            SetupNumber(sweepTo, "sweepTo", 0, 12000, 6000, 1, 0);
            SetupNumber(sweepTime, "sweepTime", 0.1m, 3600, 10, 1, 1);
            sweepChannel.SelectedIndexChanged += (sender, args) => UpdateSweepRange();
            sweepChannel.SelectedIndex = 0;
            Place(group, sweepChannel, 10, 20, 170);
            Place(group, sweepTime, 190, 20, 60);
            Place(group, NewLabel("s"), 254, 20, 30);
            Place(group, NewLabel("Od"), 10, 48, 26);
            Place(group, sweepFrom, 38, 48, 90);
            Place(group, NewLabel("do"), 136, 48, 24);
            Place(group, sweepTo, 162, 48, 90);
            Button start = NewButton("sweepStart", "Start");
            start.Click += (sender, args) => StartSweep();
            Place(group, start, 38, 76, 90);
            Button stop = NewButton("sweepStop", "Zatrzymaj");
            stop.Click += (sender, args) => Send("sweep off", null);
            Place(group, stop, 162, 76, 90);
            return group;
        }

        private Control BuildCalibrationGroup()
        {
            GroupBox group = NewGroup("Kalibracja napięć");
            group.Size = Dpi.Size(302, 102);
            SetupNumber(vccBox, "vccBox", 4, 5.5m, 5, 0.01m, 3);
            SetupNumber(ecuBox, "ecuBox", 4, 5.5m, 5, 0.01m, 3);
            SetupNumber(ntcBox, "ntcBox", 0, 10000, 0, 5, 0);
            Place(group, NewLabel("Zmierzone 5 V testera"), 10, 20, 170);
            Place(group, vccBox, 190, 20, 70);
            Place(group, NewLabel("V"), 264, 20, 30);
            Place(group, NewLabel("Zmierzone 5 V Speeduino"), 10, 47, 170);
            Place(group, ecuBox, 190, 47, 70);
            Place(group, NewLabel("V"), 264, 47, 30);
            Place(group, NewLabel("Rezystor CLT/IAT (0 = wtórnik)"), 10, 74, 178);
            Place(group, ntcBox, 190, 74, 70);
            Place(group, NewLabel("Ω"), 264, 74, 30);
            vccBox.ValueChanged += (sender, args) => SendCalibration("vcc", vccBox);
            ecuBox.ValueChanged += (sender, args) => SendCalibration("vecu", ecuBox);
            ntcBox.ValueChanged += (sender, args) => SendCalibration("rntc", ntcBox);
            return group;
        }

        private Control BuildTerminal()
        {
            TableLayoutPanel panel = new TableLayoutPanel();
            panel.Dock = DockStyle.Fill;
            panel.Margin = Dpi.Pad(0, 6, 0, 0);
            panel.RowCount = 2;
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi.Px(28)));
            logBox.Name = "logBox";
            logBox.Dock = DockStyle.Fill;
            logBox.Multiline = true;
            logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Vertical;
            logBox.BackColor = Color.White;
            logBox.Font = new Font("Consolas", 9F);
            commandBox.Name = "commandBox";
            commandBox.Dock = DockStyle.Fill;
            commandBox.Font = new Font("Consolas", 9F);
            commandBox.KeyDown += (sender, args) =>
            {
                if (args.KeyCode == Keys.Enter && commandBox.Text.Trim().Length > 0)
                {
                    settingsLoaded = false;
                    Send(commandBox.Text.Trim(), null);
                    commandBox.Clear();
                    args.SuppressKeyPress = true;
                }
            };
            toolTip.SetToolTip(commandBox, "Komenda testera i Enter. Lista: help");
            panel.Controls.Add(logBox, 0, 0);
            panel.Controls.Add(commandBox, 0, 1);
            deviceControls.Add(commandBox);
            return panel;
        }

        private static GroupBox NewGroup(string title)
        {
            GroupBox group = new GroupBox();
            group.Text = title;
            group.Margin = Dpi.Pad(0, 0, 0, 4);
            return group;
        }

        private static Label NewLabel(string text)
        {
            Label label = new Label();
            label.Text = text;
            label.Dock = DockStyle.Fill;
            label.TextAlign = ContentAlignment.MiddleLeft;
            return label;
        }

        private static void AddHeader(TableLayoutPanel table, string text, int column)
        {
            Label label = NewLabel(text);
            label.ForeColor = Color.DimGray;
            label.TextAlign = column == 5 ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleCenter;
            table.Controls.Add(label, column, 0);
        }

        private static Button NewButton(string name, string text)
        {
            Button button = new Button();
            button.Name = name;
            button.Text = text;
            return button;
        }

        private static void Place(Control parent, Control child, int x, int y, int width)
        {
            child.Dock = DockStyle.None;
            child.AutoSize = false;
            child.SetBounds(Dpi.Px(x), Dpi.Px(y), Dpi.Px(width), Dpi.Px(child is Button ? 26 : 23));
            parent.Controls.Add(child);
        }

        private static void SetupNumber(NumericUpDown box, string name, decimal min, decimal max,
            decimal value, decimal step, int decimals)
        {
            box.Name = name;
            box.DecimalPlaces = decimals;
            box.Minimum = min;
            box.Maximum = max;
            box.Increment = step;
            box.Value = value;
            box.TextAlign = HorizontalAlignment.Right;
        }

        // ------------------------------------------------------------ połączenie

        private void RefreshPorts()
        {
            string[] names = SerialPort.GetPortNames().Distinct().OrderBy(name => name.Length).ThenBy(name => name).ToArray();
            string signature = string.Join("|", names);
            if (signature == knownPorts || client != null || portBox.DroppedDown)
            {
                return;
            }
            knownPorts = signature;
            Dictionary<string, string> descriptions = DescribePorts();
            string previous = SelectedPort();
            portBox.Items.Clear();
            PortItem best = null;
            foreach (string name in names)
            {
                string description;
                PortItem item = new PortItem();
                item.Port = name;
                item.Description = descriptions.TryGetValue(name, out description) ? name + "  " + description : name;
                portBox.Items.Add(item);
                bool looksLikeMega = Regex.IsMatch(item.Description, "arduino|mega|ch340|usb", RegexOptions.IgnoreCase);
                if (name == previous || best == null || looksLikeMega && best.Port != previous)
                {
                    best = item;
                }
            }
            if (best != null)
            {
                portBox.SelectedItem = best;
            }
            else
            {
                portBox.Text = "";
            }
        }

        private static Dictionary<string, string> DescribePorts()
        {
            Dictionary<string, string> result = new Dictionary<string, string>();
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT Name FROM Win32_PnPEntity WHERE Name LIKE '%(COM%'"))
                {
                    foreach (ManagementBaseObject device in searcher.Get())
                    {
                        string name = (string)device["Name"];
                        Match match = Regex.Match(name, @"^(.*)\s*\((COM\d+)\)");
                        if (match.Success)
                        {
                            result[match.Groups[2].Value] = match.Groups[1].Value.Trim();
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Bez opisów z WMI zostają same nazwy portów.
            }
            return result;
        }

        private string SelectedPort()
        {
            // Wpisany ręcznie port ma pierwszeństwo przed ostatnio wybraną pozycją listy.
            PortItem item = portBox.SelectedItem as PortItem;
            return item != null && item.Description == portBox.Text ? item.Port : portBox.Text.Trim();
        }

        private void Connect(string port)
        {
            if (port.Length == 0)
            {
                SetStatus("Wybierz port COM testera", Color.Firebrick);
                return;
            }
            TesterClient created = new TesterClient(port, SynchronizationContext.Current);
            client = created;
            settingsLoaded = false;
            lastState = null;
            connectButton.Text = "Rozłącz";
            portBox.Enabled = false;
            SetStatus("Łączenie z " + port + "…", Color.DarkOrange);
            // Zdarzenia starego połączenia mogą nadejść już po rozłączeniu.
            created.Connected += () =>
            {
                if (client == created)
                {
                    SetOnline(true);
                    SetStatus("Połączony: " + port, Color.SeaGreen);
                }
            };
            created.StateReceived += state =>
            {
                if (client == created)
                {
                    ShowState(state);
                }
            };
            created.LineLogged += line =>
            {
                if (client == created)
                {
                    AppendLog(line);
                }
            };
            created.Disconnected += reason =>
            {
                if (client == created)
                {
                    AppendLog("Rozłączono: " + reason);
                    Disconnect(reason ?? "Rozłączono", Color.Firebrick);
                }
            };
            created.Start();
        }

        private void Disconnect(string status, Color color)
        {
            TesterClient closing = client;
            client = null;
            if (closing != null)
            {
                closing.Dispose();
            }
            SetOnline(false);
            connectButton.Text = "Połącz";
            portBox.Enabled = true;
            rpmLabel.Text = "– obr/min";
            SetStatus(status, color);
        }

        private void SetOnline(bool value)
        {
            online = value;
            foreach (Control control in deviceControls)
            {
                control.Enabled = value;
            }
            stopButton.BackColor = value ? Color.FromArgb(200, 40, 40) : Color.Silver;
        }

        private void SetStatus(string status, Color color)
        {
            statusLabel.Text = status;
            statusLabel.ForeColor = color;
            toolTip.SetToolTip(statusLabel, status);
        }

        private void AppendLog(string line)
        {
            if (logBox.TextLength > 60000)
            {
                logBox.Text = logBox.Text.Substring(30000);
            }
            logBox.AppendText(line + Environment.NewLine);
        }

        private void Send(string command, string key)
        {
            if (online && client != null)
            {
                client.Send(command, key);
            }
        }

        // ------------------------------------------------------------ stan testera

        private void ShowState(TesterState state)
        {
            lastState = state;
            rpmLabel.Text = state.ActualRpm.ToString("0", CultureInfo.CurrentCulture) + " obr/min";
            foreach (ChannelRow row in rows)
            {
                row.ApplyState(state, client.IsPending(row.Spec.Key, state));
            }
            if (!client.IsPending("demo", state))
            {
                demoButton.Checked = state.Demo;
            }
            if (!client.IsPending("inv", state))
            {
                invertBox.Checked = state.Inverted;
            }
            for (int index = 0; index < switches.Count; index++)
            {
                if (!client.IsPending(SwitchKeys[index], state))
                {
                    switches[index].Checked = (state.SwitchMask & (1 << index)) != 0;
                }
            }
            wheelLabel.Text = string.Format(CultureInfo.CurrentCulture, "Teraz: {0}-{1}{2}, wałek: {3}, max {4:0} obr/min",
                state.Teeth, state.Missing, state.OnCam ? " (na wałku)" : "",
                CamShortTitles[Math.Min(state.CamType, CamShortTitles.Length - 1)], state.MaxRpm);

            // Pola koła i kalibracji edytuje użytkownik, więc wczytujemy je tylko raz,
            // po połączeniu albo po komendzie, która mogła je zmienić.
            if (!settingsLoaded && client.IsCurrent(state))
            {
                settingsLoaded = true;
                ShowSettings(state);
            }
        }

        private void ShowSettings(TesterState state)
        {
            acceptEdits = false;
            teethBox.Value = Math.Max(teethBox.Minimum, state.Teeth);
            missingBox.Value = Math.Min(missingBox.Maximum, state.Missing);
            camBox.SelectedIndex = Math.Min(state.CamType, CamTitles.Length - 1);
            onCamBox.Checked = state.OnCam;
            vccBox.Value = Clamp(vccBox, state.TesterVcc);
            ecuBox.Value = Clamp(ecuBox, state.EcuVcc);
            ntcBox.Value = Clamp(ntcBox, state.NtcSeriesOhm);
            acceptEdits = true;
            SelectMatchingPreset();
        }

        private static decimal Clamp(NumericUpDown box, double value)
        {
            return Math.Min(box.Maximum, Math.Max(box.Minimum, (decimal)value));
        }

        // ------------------------------------------------------------ akcje

        private void ApplyPreset()
        {
            object[] preset = WheelPresets[presetBox.SelectedIndex];
            teethBox.Value = (int)preset[1];
            missingBox.Value = (int)preset[2];
            camBox.SelectedIndex = (int)preset[3];
            onCamBox.Checked = (bool)preset[4];
            SendWheel();
        }

        private void SelectMatchingPreset()
        {
            presetBox.SelectedIndex = Array.FindIndex(WheelPresets, preset =>
                (int)preset[1] == teethBox.Value && (int)preset[2] == missingBox.Value
                && (int)preset[3] == camBox.SelectedIndex && (bool)preset[4] == onCamBox.Checked);
        }

        private void SendWheel()
        {
            if (missingBox.Value >= teethBox.Value)
            {
                MessageBox.Show(this, "Brakujących zębów musi być mniej niż wszystkich.", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!onCamBox.Checked && teethBox.Value > 128)
            {
                MessageBox.Show(this, "Koło na wale może mieć najwyżej 128 zębów.", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            SelectMatchingPreset();
            Send(string.Format(CultureInfo.InvariantCulture, "kolo {0} {1} {2} {3}",
                teethBox.Value, missingBox.Value, camBox.SelectedIndex, Bit(onCamBox.Checked)), "kolo");
        }

        private void UpdateSweepRange()
        {
            ChannelSpec spec = ChannelSpec.All[sweepChannel.SelectedIndex];
            foreach (NumericUpDown box in new[] { sweepFrom, sweepTo })
            {
                box.Minimum = -100000m;
                box.Maximum = 100000m;
                box.DecimalPlaces = spec.Decimals;
                box.Increment = spec.Step;
            }
            sweepFrom.Value = spec.Key == "rpm" ? 800m : spec.Min;
            sweepTo.Value = spec.Key == "rpm" ? 6000m : spec.Max;
            foreach (NumericUpDown box in new[] { sweepFrom, sweepTo })
            {
                box.Minimum = spec.Min;
                box.Maximum = spec.Max;
            }
        }

        private void StartSweep()
        {
            string key = ChannelSpec.All[sweepChannel.SelectedIndex].Key;
            Send(string.Format(CultureInfo.InvariantCulture, "sweep {0} {1} {2} {3}",
                key, sweepFrom.Value, sweepTo.Value, sweepTime.Value), key);
        }

        private void SendCalibration(string command, NumericUpDown box)
        {
            if (acceptEdits)
            {
                Send(command + " " + Plain(box.Value), command);
            }
        }

        private void SaveToTester()
        {
            string note = lastState != null && lastState.Values[0] > 0
                ? "Zapisane zostaną także obroty, więc tester zacznie je generować zaraz po włączeniu zasilania. Zapisać?"
                : null;
            if (note == null || MessageBox.Show(this, note, Text, MessageBoxButtons.OKCancel,
                MessageBoxIcon.Warning) == DialogResult.OK)
            {
                Send("save", null);
            }
        }

        private void Reload(string command)
        {
            Send(command, null);
            settingsLoaded = false;
        }

        // ------------------------------------------------------------ profile

        private void SaveProfile()
        {
            if (lastState == null)
            {
                return;
            }
            using (SaveFileDialog dialog = new SaveFileDialog())
            {
                dialog.Filter = "Profil testera (*.txt)|*.txt";
                dialog.FileName = "profil.txt";
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    File.WriteAllLines(dialog.FileName, ProfileCommands(lastState), Encoding.UTF8);
                }
            }
        }

        // Obrotów celowo nie ma w profilu: wczytanie pliku nie uruchamia silnika.
        private static List<string> ProfileCommands(TesterState state)
        {
            List<string> commands = new List<string>();
            commands.Add(string.Format(CultureInfo.InvariantCulture, "kolo {0} {1} {2} {3}",
                state.Teeth, state.Missing, state.CamType, Bit(state.OnCam)));
            commands.Add("inv " + Bit(state.Inverted));
            commands.Add("vcc " + state.TesterVcc.ToString("0.000", CultureInfo.InvariantCulture));
            commands.Add("vecu " + state.EcuVcc.ToString("0.000", CultureInfo.InvariantCulture));
            commands.Add("rntc " + state.NtcSeriesOhm.ToString("0", CultureInfo.InvariantCulture));
            for (int index = 1; index < ChannelSpec.All.Length; index++)
            {
                commands.Add(ChannelSpec.All[index].Key + " "
                    + state.Values[index].ToString("0.##", CultureInfo.InvariantCulture));
            }
            return commands;
        }

        private void LoadProfile()
        {
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Filter = "Profil testera (*.txt)|*.txt";
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
                HashSet<string> allowed = new HashSet<string>(ChannelSpec.All.Skip(1).Select(spec => spec.Key));
                allowed.UnionWith(new[] { "kolo", "inv", "vcc", "vecu", "rntc" });
                List<string> commands = new List<string>();
                foreach (string line in File.ReadAllLines(dialog.FileName, Encoding.UTF8))
                {
                    string command = line.Trim();
                    if (command.Length == 0)
                    {
                        continue;
                    }
                    if (command.Length > 60 || !allowed.Contains(command.Split(' ')[0]))
                    {
                        MessageBox.Show(this, "To nie jest profil testera. Nieznana linia:\n" + command, Text,
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }
                    commands.Add(command);
                }
                foreach (string command in commands)
                {
                    Send(command, command.Split(' ')[0]);
                }
                settingsLoaded = false;
            }
        }

        private static string Bit(bool value)
        {
            return value ? "1" : "0";
        }

        private static string Plain(decimal value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
