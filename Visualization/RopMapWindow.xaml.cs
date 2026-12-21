using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MiniROP.Visualization
{
    public enum ElevatorVisualState { Closed, Accepted202Moving, AutoCloseTimer3s, HoldOpen }
    public enum CctvVisualState { Clear, StaleTtlSlow, ObjectDetectedStop }

    public interface IRopMapController
    {
        void SetBanner(string message);
        void SwitchFloor(int floor);
        void SpawnRobot(string robotId, string nodeId, string statusText = "IDLE", int? explicitFloor = null);
        void SetRobotStatus(string robotId, string statusText, bool isFault = false);
        void SetSpeedGate(bool isOpen, string label = "GATE-01");
        void SetElevatorState(ElevatorVisualState state, string detail = "");
        void SetNodeIsolated(string nodeId, bool isIsolated);
        void SetCctvZone(CctvVisualState state, string detail = "");
        void SetCorridorMutex(string? ownerRobotId);
        void SetVdaRoute(IReadOnlyList<string> baseNodes, IReadOnlyList<string>? horizonNodes = null);
        Task MoveRobotAsync(string robotId, string fromNode, string toNode, int durationMs, CancellationToken ct = default);
        Task MoveElevatorFloorAsync(int targetFloor, int durationMs, string? ridingRobotId = null, CancellationToken ct = default);
        CancellationToken ResetForExternalScenario(double initialEvFloor, int viewFloor, string banner);
        Task MoveRobotPartialAsync(string robotId, string fromNode, string toNode, double ratio, int durationMs, CancellationToken ct = default);
    }

    public partial class RopMapWindow : Window, IRopMapController
    {
        private sealed record MapNodeDef(string Id, int Floor, Point Pos, string Label, bool IsPocket = false);
        private sealed record RoomZoneDef(int Floor, Rect Bounds, string Title, Color Fill, Color Stroke, bool IsDashed = false);

        private sealed class RobotVisual
        {
            public string RobotId { get; init; } = "";
            public int Floor { get; set; } = 1;
            public Point Position { get; set; }
            public Border Root { get; init; } = null!;
            public TextBlock StateText { get; init; } = null!;
        }

        // 빌딩 전체 층 목록 (상단부터 8F -> 1F)
        private static readonly int[] BuildingFloors = { 8, 5, 4, 3, 2, 1 };
        private static readonly int[] TabFloors = { 1, 2, 3, 4, 5, 8 };

        private readonly Dictionary<string, MapNodeDef> _nodeDefs = new();
        private readonly Dictionary<string, string> _nodeAliases = new();
        private readonly List<(int Floor, string A, string B)> _edges = new();
        private readonly List<RoomZoneDef> _rooms = new();

        private readonly Dictionary<string, RobotVisual> _robots = new();
        private readonly HashSet<string> _isolatedNodes = new();
        private readonly Dictionary<int, Button> _floorTabButtons = new();
        private readonly Dictionary<int, Border> _shaftFloorRows = new();
        private readonly Dictionary<int, TextBlock> _shaftRobotCountBadges = new();

        private IReadOnlyList<string> _activeBaseRoute = Array.Empty<string>();
        private IReadOnlyList<string> _activeHorizonRoute = Array.Empty<string>();

        private int _activeFloor = 1;
        private double _currentEvFloor = 8.0; // EX-007 초기값(8F 대기)과 동일하게 시작
        private ElevatorVisualState _evState = ElevatorVisualState.Closed;
        private string _evDetail = "8F 대기";

        private bool _isGateOpen;
        private string _gateLabelText = "CLOSED_LOCKED";

        private CctvVisualState _cctvState = CctvVisualState.Clear;
        private string _cctvDetail = "CCTV: TTL OK";

        private string? _corridorMutexOwner;

        // 좌측 수직 샤프트 엘리베이터 카 컨트롤
        private Border _shaftEvCar = null!;
        private TextBlock _shaftEvCarText = null!;

        // 우측 현재 층 동적 설비 컨트롤 참조
        private Border? _floorEvDoorBar;
        private TextBlock? _floorEvStatusText;
        private Rectangle? _gateTopFlap;
        private Rectangle? _gateBottomFlap;
        private TextBlock? _gateStatusText;
        private Ellipse? _cctvFovShape;
        private TextBlock? _cctvStatusText;
        private Border? _corridorZoneBorder;
        private TextBlock? _corridorZoneLabel;

        private CancellationTokenSource? _demoCts;

        public RopMapWindow()
        {
            InitializeComponent();
            BuildBuildingTopology();
            BuildFloorTabs();
            BuildVerticalShaft();
            DrawBackgroundGrid();
            SwitchFloor(1);
        }

        private static SolidColorBrush Rgb(byte r, byte g, byte b, byte a = 255)
            => new(Color.FromArgb(a, r, g, b));

        private void RunOnUi(Action action)
        {
            if (Dispatcher.CheckAccess()) action();
            else Dispatcher.Invoke(action);
        }

        private Task RunOnUiAsync(Func<Task> func)
        {
            if (Dispatcher.CheckAccess()) return func();
            return Dispatcher.InvokeAsync(func).Task.Unwrap();
        }

        // ==================== 1. 다층 빌딩 토폴로지(노드·방·설비) 정의 ====================

        private void BuildBuildingTopology()
        {
            _nodeDefs.Clear();
            _nodeAliases.Clear();
            _edges.Clear();
            _rooms.Clear();

            // --- [1F] 보안 로비, 스피드게이트 라인, 승강장 대기홀 ---
            _rooms.AddRange(new[]
            {
                new RoomZoneDef(1, new Rect(30, 35, 220, 145), "INBOUND CARGO DOCK", Color.FromArgb(40, 30, 58, 138), Color.FromRgb(37, 99, 235)),
                new RoomZoneDef(1, new Rect(30, 360, 220, 145), "VISITOR RECEPTION", Color.FromArgb(35, 30, 41, 59), Color.FromRgb(71, 85, 105)),
                new RoomZoneDef(1, new Rect(370, 35, 260, 120), "ACS SECURITY CONTROL ROOM", Color.FromArgb(35, 127, 29, 29), Color.FromRgb(185, 28, 28), true),
                new RoomZoneDef(1, new Rect(430, 385, 280, 120), "AMR CHARGING BAY (1F)", Color.FromArgb(35, 6, 78, 59), Color.FromRgb(16, 185, 129), true),
                new RoomZoneDef(1, new Rect(835, 195, 100, 150), "EV-01 SHAFT", Color.FromArgb(65, 30, 41, 59), Color.FromRgb(100, 116, 139))
            });

            AddNode(1, "DOCK_1F", new Point(95, 115), "DOCK_1F");
            AddNode(1, "N1_LOBBY", new Point(95, 270), "N1_LOBBY");
            AddNode(1, "N2_GATE_WAIT", new Point(245, 270), "N2_GATE_WAIT");
            AddNode(1, "GATE_1", new Point(355, 270), "GATE-01");
            AddNode(1, "N3_SECURE", new Point(470, 270), "N3_SECURE");
            AddNode(1, "LOBBY_HUB", new Point(610, 270), "LOBBY_HUB");
            AddNode(1, "CHG_1F", new Point(575, 445), "CHG_1F", isPocket: true);
            AddNode(1, "N2_WAIT", new Point(745, 270), "N2_WAIT");
            AddNode(1, "N3_CABIN_1F", new Point(885, 270), "N3_CABIN");

            AddEdge(1, "DOCK_1F", "N1_LOBBY");
            AddEdge(1, "N1_LOBBY", "N2_GATE_WAIT");
            AddEdge(1, "N2_GATE_WAIT", "GATE_1");
            AddEdge(1, "GATE_1", "N3_SECURE");
            AddEdge(1, "N3_SECURE", "LOBBY_HUB");
            AddEdge(1, "LOBBY_HUB", "CHG_1F");
            AddEdge(1, "LOBBY_HUB", "N2_WAIT");
            AddEdge(1, "N2_WAIT", "N3_CABIN_1F");

            // --- [5F] 스마트 오피스: 단일차선 협로(포켓) + 교차로(N2 LWT) + 우회로(N6) + 사각지대 CCTV ---
            _rooms.AddRange(new[]
            {
                new RoomZoneDef(5, new Rect(35, 35, 360, 120), "R&D LAB A (ROBOTICS)", Color.FromArgb(35, 30, 41, 59), Color.FromRgb(71, 85, 105)),
                new RoomZoneDef(5, new Rect(430, 35, 270, 120), "MEETING ROOM B", Color.FromArgb(35, 30, 41, 59), Color.FromRgb(71, 85, 105)),
                new RoomZoneDef(5, new Rect(35, 385, 360, 120), "EXECUTIVE LOUNGE", Color.FromArgb(35, 30, 41, 59), Color.FromRgb(71, 85, 105)),
                new RoomZoneDef(5, new Rect(835, 195, 100, 150), "EV-01 SHAFT", Color.FromArgb(65, 30, 41, 59), Color.FromRgb(100, 116, 139))
            });

            // 5F은 우측 EV(885,270)에서 내려 좌측 오피스 깊숙이 배송하는 실제 빌딩 동선 구조
            AddNode(5, "N3_CABIN_5F", new Point(885, 270), "N3_CABIN");
            AddNode(5, "N4", new Point(765, 270), "N4 (승강장홀)");
            AddNode(5, "CORR_E", new Point(645, 270), "CORR_E");
            AddNode(5, "POCKET_1", new Point(645, 185), "POCKET_1 (회피)", isPocket: true);
            AddNode(5, "CORR_W", new Point(485, 270), "CORR_W");
            AddNode(5, "N2", new Point(355, 270), "N2 (교차로)");
            AddNode(5, "N6", new Point(355, 435), "N6 (남측우회)");
            AddNode(5, "N5", new Point(205, 270), "N5 (코너진입)");
            AddNode(5, "ST_501", new Point(85, 270), "ST_501 (목적지)");
            AddNode(5, "ST_502", new Point(205, 110), "ST_502 (서브)");

            AddEdge(5, "N3_CABIN_5F", "N4");
            AddEdge(5, "N4", "CORR_E");
            AddEdge(5, "CORR_E", "POCKET_1");
            AddEdge(5, "CORR_E", "CORR_W"); // 단일 차선 협로 구간
            AddEdge(5, "CORR_W", "N2");
            AddEdge(5, "N2", "N5");         // 주 경로
            AddEdge(5, "CORR_W", "N6");     // N2 격리 시 우회 진입
            AddEdge(5, "N6", "N5");         // N2 격리 시 우회 복귀
            AddEdge(5, "N5", "ST_501");     // CCTV 사각지대 감시 구간
            AddEdge(5, "N5", "ST_502");

            // --- [2F, 3F, 4F, 8F] 중간 기준층 및 승강기 대기층 표준 순환 레이아웃 ---
            foreach (int f in new[] { 2, 3, 4, 8 })
            {
                string zoneName = f == 8 ? "8F PENTHOUSE / EV STANDBY FLOOR" : $"{f}F STANDARD OFFICE WING";
                _rooms.AddRange(new[]
                {
                    new RoomZoneDef(f, new Rect(60, 50, 660, 140), $"{zoneName} - NORTH", Color.FromArgb(30, 30, 41, 59), Color.FromRgb(51, 65, 85)),
                    new RoomZoneDef(f, new Rect(60, 350, 660, 140), $"{zoneName} - SOUTH", Color.FromArgb(30, 30, 41, 59), Color.FromRgb(51, 65, 85)),
                    new RoomZoneDef(f, new Rect(835, 195, 100, 150), "EV-01 SHAFT", Color.FromArgb(65, 30, 41, 59), Color.FromRgb(100, 116, 139))
                });

                AddNode(f, $"N3_CABIN_{f}F", new Point(885, 270), "N3_CABIN");
                AddNode(f, $"F{f}_HALL", new Point(755, 270), $"{f}F_HALL");
                AddNode(f, $"F{f}_MID", new Point(450, 270), $"{f}F_MID");
                AddNode(f, $"F{f}_DESK", new Point(140, 270), $"{f}F_DESK");

                AddEdge(f, $"N3_CABIN_{f}F", $"F{f}_HALL");
                AddEdge(f, $"F{f}_HALL", $"F{f}_MID");
                AddEdge(f, $"F{f}_MID", $"F{f}_DESK");
            }

            // 기존 Ex004~Ex008 러너 노드명 하위 호환 별칭 등록
            _nodeAliases["N1"] = "N1_LOBBY";
            _nodeAliases["N1_1F"] = "N1_LOBBY";
            _nodeAliases["N3"] = "N3_SECURE";
        }

        private void AddNode(int floor, string id, Point pos, string label, bool isPocket = false)
            => _nodeDefs[id] = new MapNodeDef(id, floor, pos, label, isPocket);

        private void AddEdge(int floor, string a, string b)
            => _edges.Add((floor, a, b));

        private MapNodeDef ResolveNode(string rawId, int? preferredFloor = null)
        {
            if (rawId == "N3_CABIN")
            {
                int f = preferredFloor ?? (int)Math.Round(_currentEvFloor);
                if (!BuildingFloors.Contains(f)) f = 1;
                return _nodeDefs[$"N3_CABIN_{f}F"];
            }

            if (_nodeDefs.TryGetValue(rawId, out var direct)) return direct;
            if (_nodeAliases.TryGetValue(rawId, out var mapped) && _nodeDefs.TryGetValue(mapped, out var aliased))
                return aliased;

            return _nodeDefs["N1_LOBBY"];
        }

        // ==================== 2. 좌측 수직 샤프트(8F~1F) & 층 탭 생성 ====================

        private static double GetShaftYForFloor(double floor)
        {
            // BuildingFloors: index 0 = 8F (Y=30), index 5 = 1F (Y=455)
            // 5F~8F 구간도 자연스럽게 비례 이동하도록 연속 보간
            var anchors = new (double Floor, double Y)[]
            {
                (8, 35), (5, 120), (4, 205), (3, 290), (2, 375), (1, 460)
            };

            for (int i = 0; i < anchors.Length - 1; i++)
            {
                var hi = anchors[i];
                var lo = anchors[i + 1];
                if (floor <= hi.Floor && floor >= lo.Floor)
                {
                    double t = (hi.Floor - floor) / (hi.Floor - lo.Floor);
                    return hi.Y + (lo.Y - hi.Y) * t;
                }
            }
            return floor > 8 ? 35 : 460;
        }

        private void BuildFloorTabs()
        {
            FloorTabPanel.Children.Clear();
            _floorTabButtons.Clear();

            foreach (int f in TabFloors)
            {
                var btn = new Button
                {
                    Content = f == 1 ? "1F 로비" : f == 5 ? "5F 오피스" : $"{f}F",
                    Tag = f,
                    Margin = new Thickness(4, 0, 0, 0),
                    Padding = new Thickness(11, 5, 11, 5),
                    BorderThickness = new Thickness(1),
                    FontWeight = FontWeights.Bold,
                    Cursor = Cursors.Hand
                };
                btn.Click += (_, _) => SwitchFloor(f);
                _floorTabButtons[f] = btn;
                FloorTabPanel.Children.Add(btn);
            }
        }

        private void BuildVerticalShaft()
        {
            ShaftCanvas.Children.Clear();
            _shaftFloorRows.Clear();
            _shaftRobotCountBadges.Clear();

            // 엘리베이터 수직 레일 트랙 배경
            var shaftTrack = new Border
            {
                Width = 78,
                Height = 500,
                Background = Rgb(8, 13, 26),
                BorderBrush = Rgb(51, 65, 85),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(6)
            };
            Canvas.SetLeft(shaftTrack, 152);
            Canvas.SetTop(shaftTrack, 20);
            ShaftCanvas.Children.Add(shaftTrack);

            var guideLine = new Line
            {
                X1 = 191,
                Y1 = 28,
                X2 = 191,
                Y2 = 512,
                Stroke = Rgb(30, 41, 59),
                StrokeThickness = 2,
                StrokeDashArray = new DoubleCollection { 3, 3 }
            };
            ShaftCanvas.Children.Add(guideLine);

            // 8F ~ 5F 사이 생략 점선 안내
            var skipLabel = new TextBlock
            {
                Text = "⋮ (6F~7F)",
                Foreground = Rgb(100, 116, 139),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold
            };
            Canvas.SetLeft(skipLabel, 18);
            Canvas.SetTop(skipLabel, 84);
            ShaftCanvas.Children.Add(skipLabel);

            foreach (int f in BuildingFloors)
            {
                double y = GetShaftYForFloor(f);
                int capturedFloor = f;

                var row = new Border
                {
                    Width = 140,
                    Height = 46,
                    CornerRadius = new CornerRadius(6),
                    Background = Rgb(30, 41, 59),
                    BorderBrush = Rgb(51, 65, 85),
                    BorderThickness = new Thickness(1.5),
                    Padding = new Thickness(8, 4, 8, 4),
                    Cursor = Cursors.Hand
                };
                row.MouseLeftButtonDown += (_, _) => SwitchFloor(capturedFloor);

                var countBadge = new TextBlock
                {
                    Text = "0대",
                    FontSize = 10.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = Rgb(148, 163, 184),
                    VerticalAlignment = VerticalAlignment.Center
                };
                _shaftRobotCountBadges[f] = countBadge;

                string subName = f switch
                {
                    1 => "보안로비/게이트",
                    5 => "협로/교차로/CCTV",
                    8 => "승강기 대기층",
                    _ => "일반 오피스"
                };

                var dp = new DockPanel();
                DockPanel.SetDock(countBadge, Dock.Right);
                dp.Children.Add(countBadge);
                dp.Children.Add(new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = $"{f}F", Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 12.5 },
                        new TextBlock { Text = subName, Foreground = Rgb(148, 163, 184), FontSize = 9.5 }
                    }
                });

                row.Child = dp;
                Canvas.SetLeft(row, 6);
                Canvas.SetTop(row, y - 23);
                ShaftCanvas.Children.Add(row);
                _shaftFloorRows[f] = row;
            }

            // 수직 샤프트 위를 움직이는 엘리베이터 케이지(EV-01)
            _shaftEvCarText = new TextBlock
            {
                Text = "EV-01\nCLOSED",
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _shaftEvCar = new Border
            {
                Width = 66,
                Height = 42,
                CornerRadius = new CornerRadius(6),
                Background = Rgb(30, 58, 138),
                BorderBrush = Rgb(248, 113, 113),
                BorderThickness = new Thickness(2),
                Child = _shaftEvCarText
            };
            ShaftCanvas.Children.Add(_shaftEvCar);
            UpdateShaftElevatorVisual();
        }

        private void UpdateShaftElevatorVisual()
        {
            double y = GetShaftYForFloor(_currentEvFloor);
            Canvas.SetLeft(_shaftEvCar, 158);
            Canvas.SetTop(_shaftEvCar, y - 21);

            var (stroke, shortState) = _evState switch
            {
                ElevatorVisualState.Accepted202Moving => (Rgb(250, 204, 21), "MOVING"),
                ElevatorVisualState.AutoCloseTimer3s => (Rgb(251, 146, 60), "3.0s OPEN"),
                ElevatorVisualState.HoldOpen => (Rgb(74, 222, 128), "HOLD_OPEN"),
                _ => (Rgb(248, 113, 113), "CLOSED")
            };

            _shaftEvCar.BorderBrush = stroke;
            _shaftEvCarText.Text = $"EV-01\n{shortState}";
            TxtEvSummary.Text = $"EV-01 : {Math.Round(_currentEvFloor)}F ({shortState}) {(_evDetail != "" ? $"· {_evDetail}" : "")}";

            // 현재 활성 층 평면도의 승강장 도어 상태도 함께 갱신
            if (_floorEvDoorBar != null && _floorEvStatusText != null)
            {
                bool isHere = Math.Abs(_currentEvFloor - _activeFloor) < 0.15;
                var floorDoorBrush = isHere ? stroke : Rgb(100, 116, 139);
                _floorEvDoorBar.Background = floorDoorBrush;
                _floorEvStatusText.Text = isHere
                    ? $"EV-01 착상 ({shortState})\n{_evDetail}"
                    : $"EV-01 타층 위치 ({_currentEvFloor:0.0}F)\n승강장 도어 잠김";
                _floorEvStatusText.Foreground = isHere ? stroke : Rgb(148, 163, 184);
            }
        }

        private void UpdateFloorRobotCounts()
        {
            foreach (int f in BuildingFloors)
            {
                int cnt = _robots.Values.Count(r => r.Floor == f);
                if (_shaftRobotCountBadges.TryGetValue(f, out var badge))
                {
                    badge.Text = cnt > 0 ? $"🤖 {cnt}대" : "-";
                    badge.Foreground = cnt > 0 ? Rgb(56, 189, 248) : Rgb(100, 116, 139);
                }
            }
        }

        // ==================== 3. 우측 활성 층 CAD 평면도 렌더링 ====================

        private void DrawBackgroundGrid()
        {
            GridLayer.Children.Clear();
            for (int x = 40; x < 960; x += 40)
            {
                GridLayer.Children.Add(new Line
                {
                    X1 = x,
                    Y1 = 0,
                    X2 = x,
                    Y2 = 540,
                    Stroke = Rgb(15, 23, 42),
                    StrokeThickness = 1
                });
            }
            for (int y = 40; y < 540; y += 40)
            {
                GridLayer.Children.Add(new Line
                {
                    X1 = 0,
                    Y1 = y,
                    X2 = 960,
                    Y2 = y,
                    Stroke = Rgb(15, 23, 42),
                    StrokeThickness = 1
                });
            }
        }

        public void SwitchFloor(int floor) => RunOnUi(() =>
        {
            if (!BuildingFloors.Contains(floor)) floor = 1;
            _activeFloor = floor;

            TxtActiveFloorBadge.Text = $"{floor}F";
            TxtActiveFloorTitle.Text = floor switch
            {
                1 => "1F SECURITY LOBBY  |  스피드게이트(ACS) · 화물 도크 · 승강장 대기홀",
                5 => "5F SMART OFFICE  |  단일차선 협로(포켓 양보) · 교차로 LWT 격리 · 사각지대 CCTV",
                8 => "8F EV STANDBY FLOOR  |  승강기 초기 대기층 및 펜트하우스 홀",
                _ => $"{floor}F STANDARD OFFICE  |  기준층 순환 복도"
            };

            foreach (var (f, btn) in _floorTabButtons)
            {
                bool active = f == floor;
                btn.Background = active ? Rgb(37, 99, 235) : Rgb(30, 41, 59);
                btn.Foreground = active ? Brushes.White : Rgb(148, 163, 184);
                btn.BorderBrush = active ? Rgb(96, 165, 250) : Rgb(51, 65, 85);
            }

            foreach (var (f, row) in _shaftFloorRows)
            {
                bool active = f == floor;
                row.Background = active ? Rgb(23, 37, 84) : Rgb(30, 41, 59);
                row.BorderBrush = active ? Rgb(56, 189, 248) : Rgb(51, 65, 85);
            }

            RenderActiveFloorMap();
        });

        private void RenderActiveFloorMap()
        {
            RoomLayer.Children.Clear();
            EdgeLayer.Children.Clear();
            RouteLayer.Children.Clear();
            FacilityLayer.Children.Clear();
            NodeLayer.Children.Clear();

            _floorEvDoorBar = null;
            _floorEvStatusText = null;
            _gateTopFlap = null;
            _gateBottomFlap = null;
            _gateStatusText = null;
            _cctvFovShape = null;
            _cctvStatusText = null;
            _corridorZoneBorder = null;
            _corridorZoneLabel = null;

            // 1. 방/벽체 구획 렌더링
            foreach (var r in _rooms.Where(x => x.Floor == _activeFloor))
            {
                var box = new Border
                {
                    Width = r.Bounds.Width,
                    Height = r.Bounds.Height,
                    Background = new SolidColorBrush(r.Fill),
                    BorderBrush = new SolidColorBrush(r.Stroke),
                    BorderThickness = new Thickness(1.5),
                    CornerRadius = new CornerRadius(8),
                    Child = new TextBlock
                    {
                        Text = r.Title,
                        Foreground = new SolidColorBrush(r.Stroke),
                        FontSize = 11.5,
                        FontWeight = FontWeights.Bold,
                        Margin = new Thickness(10, 8, 0, 0)
                    }
                };
                Canvas.SetLeft(box, r.Bounds.X);
                Canvas.SetTop(box, r.Bounds.Y);
                RoomLayer.Children.Add(box);
            }

            // 2. 층별 특수 설비 구역 (1F 스피드게이트 / 5F 협로 Mutex & 사각지대 CCTV / 공통 EV 도어)
            DrawFloorFacilities(_activeFloor);

            // 3. 기본 간선
            foreach (var (_, a, b) in _edges.Where(e => e.Floor == _activeFloor))
            {
                var p1 = _nodeDefs[a].Pos;
                var p2 = _nodeDefs[b].Pos;
                EdgeLayer.Children.Add(new Line
                {
                    X1 = p1.X,
                    Y1 = p1.Y,
                    X2 = p2.X,
                    Y2 = p2.Y,
                    Stroke = Rgb(51, 65, 85),
                    StrokeThickness = 3.5
                });
            }

            // 4. VDA 5050 Base / Horizon 경로 오버레이
            RenderVdaRouteOverlay();

            // 5. 노드 원형 & LWT 격리 배지
            foreach (var node in _nodeDefs.Values.Where(n => n.Floor == _activeFloor))
            {
                DrawFloorNode(node);
            }

            // 6. 현재 층에 있는 로봇만 표시
            foreach (var rv in _robots.Values)
            {
                rv.Root.Visibility = rv.Floor == _activeFloor ? Visibility.Visible : Visibility.Collapsed;
            }

            UpdateShaftElevatorVisual();
            UpdateFloorRobotCounts();
        }

        private void DrawFloorFacilities(int floor)
        {
            // 공통: 우측 승강장 도어 바
            _floorEvDoorBar = new Border
            {
                Width = 9,
                Height = 76,
                CornerRadius = new CornerRadius(3),
                Background = Rgb(100, 116, 139)
            };
            Canvas.SetLeft(_floorEvDoorBar, 831);
            Canvas.SetTop(_floorEvDoorBar, 232);
            FacilityLayer.Children.Add(_floorEvDoorBar);

            _floorEvStatusText = new TextBlock
            {
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center,
                Width = 130
            };
            Canvas.SetLeft(_floorEvStatusText, 820);
            Canvas.SetTop(_floorEvStatusText, 352);
            FacilityLayer.Children.Add(_floorEvStatusText);

            if (floor == 1)
            {
                // 보안 펜스 라인 + 스피드게이트 플랩 2날개
                FacilityLayer.Children.Add(new Line
                {
                    X1 = 355,
                    Y1 = 160,
                    X2 = 355,
                    Y2 = 225,
                    Stroke = Rgb(71, 85, 105),
                    StrokeThickness = 4,
                    StrokeDashArray = new DoubleCollection { 2, 2 }
                });
                FacilityLayer.Children.Add(new Line
                {
                    X1 = 355,
                    Y1 = 315,
                    X2 = 355,
                    Y2 = 500,
                    Stroke = Rgb(71, 85, 105),
                    StrokeThickness = 4,
                    StrokeDashArray = new DoubleCollection { 2, 2 }
                });

                _gateTopFlap = new Rectangle { Width = 12, Height = 32, RadiusX = 3, RadiusY = 3 };
                _gateBottomFlap = new Rectangle { Width = 12, Height = 32, RadiusX = 3, RadiusY = 3 };
                _gateStatusText = new TextBlock { FontSize = 11, FontWeight = FontWeights.Bold };

                Canvas.SetLeft(_gateTopFlap, 349);
                Canvas.SetLeft(_gateBottomFlap, 349);
                Canvas.SetLeft(_gateStatusText, 305);
                Canvas.SetTop(_gateStatusText, 192);

                FacilityLayer.Children.Add(_gateTopFlap);
                FacilityLayer.Children.Add(_gateBottomFlap);
                FacilityLayer.Children.Add(_gateStatusText);
                ApplyGateVisual();
            }
            else if (floor == 5)
            {
                // ① 단일 차선 좁은 복도(Mutex Zone: CORR_W ~ CORR_E)
                _corridorZoneBorder = new Border
                {
                    Width = 210,
                    Height = 62,
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(1.5)
                };
                Canvas.SetLeft(_corridorZoneBorder, 460);
                Canvas.SetTop(_corridorZoneBorder, 239);
                FacilityLayer.Children.Add(_corridorZoneBorder);

                _corridorZoneLabel = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.Bold };
                Canvas.SetLeft(_corridorZoneLabel, 464);
                Canvas.SetTop(_corridorZoneLabel, 306);
                FacilityLayer.Children.Add(_corridorZoneLabel);
                ApplyCorridorVisual();

                // ② 코너 사각지대 인프라 CCTV 감지 반경 (N5 주변)
                _cctvFovShape = new Ellipse { Width = 150, Height = 150, StrokeThickness = 2 };
                Canvas.SetLeft(_cctvFovShape, 130);
                Canvas.SetTop(_cctvFovShape, 195);
                FacilityLayer.Children.Add(_cctvFovShape);

                _cctvStatusText = new TextBlock { FontSize = 11, FontWeight = FontWeights.Bold };
                Canvas.SetLeft(_cctvStatusText, 122);
                Canvas.SetTop(_cctvStatusText, 350);
                FacilityLayer.Children.Add(_cctvStatusText);
                ApplyCctvVisual();
            }
        }

        private void DrawFloorNode(MapNodeDef node)
        {
            var circle = new Ellipse
            {
                Width = 22,
                Height = 22,
                Fill = node.IsPocket ? Rgb(30, 27, 75) : Rgb(15, 23, 42),
                Stroke = node.IsPocket ? Rgb(192, 132, 252) : Rgb(148, 163, 184),
                StrokeThickness = 2.5
            };
            Canvas.SetLeft(circle, node.Pos.X - 11);
            Canvas.SetTop(circle, node.Pos.Y - 11);
            NodeLayer.Children.Add(circle);

            var lbl = new TextBlock
            {
                Text = node.Label,
                Foreground = node.IsPocket ? Rgb(216, 180, 254) : Rgb(203, 213, 225),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold
            };
            Canvas.SetLeft(lbl, node.Pos.X - 28);
            Canvas.SetTop(lbl, node.IsPocket ? node.Pos.Y - 28 : node.Pos.Y + 14);
            NodeLayer.Children.Add(lbl);

            if (_isolatedNodes.Contains(node.Id))
            {
                var badge = new Border
                {
                    Width = 36,
                    Height = 36,
                    CornerRadius = new CornerRadius(18),
                    Background = Rgb(239, 68, 68, 80),
                    BorderBrush = Rgb(248, 113, 113),
                    BorderThickness = new Thickness(2),
                    Child = new TextBlock
                    {
                        Text = "✖",
                        Foreground = Brushes.White,
                        FontSize = 16,
                        FontWeight = FontWeights.Bold,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                Canvas.SetLeft(badge, node.Pos.X - 18);
                Canvas.SetTop(badge, node.Pos.Y - 18);
                NodeLayer.Children.Add(badge);
            }
        }

        private void ApplyGateVisual()
        {
            if (_gateTopFlap == null || _gateBottomFlap == null || _gateStatusText == null) return;
            var brush = _isGateOpen ? Rgb(74, 222, 128) : Rgb(248, 113, 113);
            _gateTopFlap.Fill = brush;
            _gateBottomFlap.Fill = brush;
            Canvas.SetTop(_gateTopFlap, _isGateOpen ? 212 : 236);
            Canvas.SetTop(_gateBottomFlap, _isGateOpen ? 296 : 272);
            _gateStatusText.Text = _gateLabelText;
            _gateStatusText.Foreground = brush;
        }

        private void ApplyCctvVisual()
        {
            if (_cctvFovShape == null || _cctvStatusText == null) return;
            var (fill, stroke) = _cctvState switch
            {
                CctvVisualState.StaleTtlSlow => (Rgb(245, 158, 11, 45), Rgb(251, 191, 36)),
                CctvVisualState.ObjectDetectedStop => (Rgb(239, 68, 68, 55), Rgb(248, 113, 113)),
                _ => (Rgb(16, 185, 129, 25), Rgb(52, 211, 153))
            };
            _cctvFovShape.Fill = fill;
            _cctvFovShape.Stroke = stroke;
            _cctvStatusText.Text = _cctvDetail;
            _cctvStatusText.Foreground = stroke;
        }

        private void ApplyCorridorVisual()
        {
            if (_corridorZoneBorder == null || _corridorZoneLabel == null) return;
            bool locked = !string.IsNullOrEmpty(_corridorMutexOwner);
            _corridorZoneBorder.Background = locked ? Rgb(147, 51, 234, 42) : Rgb(71, 85, 105, 22);
            _corridorZoneBorder.BorderBrush = locked ? Rgb(192, 132, 252) : Rgb(100, 116, 139);
            _corridorZoneLabel.Text = locked
                ? $"SINGLE-LANE MUTEX LOCKED [{_corridorMutexOwner} 독점 통과 중]"
                : "SINGLE-LANE NARROW CORRIDOR (Max: 1 AMR)";
            _corridorZoneLabel.Foreground = locked ? Rgb(216, 180, 254) : Rgb(148, 163, 184);
        }

        private void RenderVdaRouteOverlay()
        {
            RouteLayer.Children.Clear();
            DrawRouteList(_activeBaseRoute, Rgb(34, 211, 238), 4.5, null);
            DrawRouteList(_activeHorizonRoute, Rgb(245, 158, 11), 3.5, new DoubleCollection { 4, 3 });
        }

        private void DrawRouteList(IReadOnlyList<string> rawNodes, Brush stroke, double thickness, DoubleCollection? dash)
        {
            if (rawNodes.Count < 2) return;
            for (int i = 0; i < rawNodes.Count - 1; i++)
            {
                var n1 = ResolveNode(rawNodes[i], _activeFloor);
                var n2 = ResolveNode(rawNodes[i + 1], _activeFloor);
                if (n1.Floor != _activeFloor || n2.Floor != _activeFloor) continue;

                RouteLayer.Children.Add(new Line
                {
                    X1 = n1.Pos.X,
                    Y1 = n1.Pos.Y,
                    X2 = n2.Pos.X,
                    Y2 = n2.Pos.Y,
                    Stroke = stroke,
                    StrokeThickness = thickness,
                    StrokeDashArray = dash
                });
            }
        }

        // ==================== 4. IRopMapController 외부 제어 API ====================

        public void SetBanner(string message) => RunOnUi(() => TxtBanner.Text = message);

        public void SpawnRobot(string robotId, string nodeId, string statusText = "IDLE", int? explicitFloor = null) => RunOnUi(() =>
        {
            var node = ResolveNode(nodeId, explicitFloor);
            if (!_robots.TryGetValue(robotId, out var rv))
            {
                bool isSecond = robotId.EndsWith("02");
                var stateTxt = new TextBlock
                {
                    Text = statusText,
                    FontSize = 9.5,
                    Foreground = Rgb(226, 232, 240),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                var root = new Border
                {
                    Width = 70,
                    Height = 38,
                    Background = robotId.StartsWith("PED") ? Rgb(217, 119, 6) : (isSecond ? Rgb(13, 148, 136) : Rgb(37, 99, 235)),
                    BorderBrush = Brushes.White,
                    BorderThickness = new Thickness(1.5),
                    CornerRadius = new CornerRadius(7),
                    Child = new StackPanel
                    {
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new TextBlock
                            {
                                Text = robotId, FontSize = 11, FontWeight = FontWeights.Bold,
                                Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center
                            },
                            stateTxt
                        }
                    }
                };
                rv = new RobotVisual { RobotId = robotId, Root = root, StateText = stateTxt };
                _robots[robotId] = rv;
                RobotLayer.Children.Add(root);
            }

            rv.Floor = node.Floor;
            rv.Position = node.Pos;
            rv.StateText.Text = statusText;
            Canvas.SetLeft(rv.Root, node.Pos.X - 35);
            Canvas.SetTop(rv.Root, node.Pos.Y - 19);

            if (ChkAutoFollow.IsChecked == true && robotId == "AMR-01" && _activeFloor != node.Floor)
                SwitchFloor(node.Floor);
            else
                rv.Root.Visibility = rv.Floor == _activeFloor ? Visibility.Visible : Visibility.Collapsed;

            UpdateFloorRobotCounts();
        });

        public void SetRobotStatus(string robotId, string statusText, bool isFault = false) => RunOnUi(() =>
        {
            if (!_robots.TryGetValue(robotId, out var rv)) return;
            rv.StateText.Text = statusText;
            rv.Root.Background = isFault
                        ? Rgb(185, 28, 28)
                        : (robotId.StartsWith("PED") ? Rgb(217, 119, 6) : (robotId.EndsWith("02") ? Rgb(13, 148, 136) : Rgb(37, 99, 235)));
        });

        public void SetSpeedGate(bool isOpen, string label = "GATE-01") => RunOnUi(() =>
        {
            _isGateOpen = isOpen;
            _gateLabelText = label;
            ApplyGateVisual();
        });

        public void SetElevatorState(ElevatorVisualState state, string detail = "") => RunOnUi(() =>
        {
            _evState = state;
            _evDetail = detail;
            UpdateShaftElevatorVisual();
        });

        public void SetNodeIsolated(string nodeId, bool isIsolated) => RunOnUi(() =>
        {
            var resolved = ResolveNode(nodeId, _activeFloor).Id;
            if (isIsolated) _isolatedNodes.Add(resolved);
            else _isolatedNodes.Remove(resolved);
            RenderActiveFloorMap();
        });

        public void SetCctvZone(CctvVisualState state, string detail = "") => RunOnUi(() =>
        {
            _cctvState = state;
            _cctvDetail = string.IsNullOrEmpty(detail) ? state.ToString() : detail;
            ApplyCctvVisual();
        });

        public void SetCorridorMutex(string? ownerRobotId) => RunOnUi(() =>
        {
            _corridorMutexOwner = ownerRobotId;
            ApplyCorridorVisual();
        });

        public void SetVdaRoute(IReadOnlyList<string> baseNodes, IReadOnlyList<string>? horizonNodes = null) => RunOnUi(() =>
        {
            _activeBaseRoute = baseNodes;
            _activeHorizonRoute = horizonNodes ?? Array.Empty<string>();
            RenderVdaRouteOverlay();
        });

        public Task MoveRobotAsync(string robotId, string fromNode, string toNode, int durationMs, CancellationToken ct = default)
            => RunOnUiAsync(async () =>
            {
                int? hintFloor = _robots.TryGetValue(robotId, out var existing) ? existing.Floor : null;
                var nStart = ResolveNode(fromNode, hintFloor);
                var nEnd = ResolveNode(toNode, nStart.Floor);

                if (!_robots.TryGetValue(robotId, out var rv))
                {
                    SpawnRobot(robotId, nStart.Id, "MOVING", nStart.Floor);
                    rv = _robots[robotId];
                }

                rv.Floor = nEnd.Floor;
                if (ChkAutoFollow.IsChecked == true && robotId == "AMR-01" && _activeFloor != rv.Floor)
                    SwitchFloor(rv.Floor);

                rv.Root.Visibility = rv.Floor == _activeFloor ? Visibility.Visible : Visibility.Collapsed;
                UpdateFloorRobotCounts();

                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < durationMs)
                {
                    ct.ThrowIfCancellationRequested();
                    double t = Math.Clamp((double)sw.ElapsedMilliseconds / durationMs, 0, 1);
                    double x = nStart.Pos.X + (nEnd.Pos.X - nStart.Pos.X) * t;
                    double y = nStart.Pos.Y + (nEnd.Pos.Y - nStart.Pos.Y) * t;
                    rv.Position = new Point(x, y);
                    Canvas.SetLeft(rv.Root, x - 35);
                    Canvas.SetTop(rv.Root, y - 19);
                    await Task.Delay(16, ct);
                }

                rv.Position = nEnd.Pos;
                Canvas.SetLeft(rv.Root, nEnd.Pos.X - 35);
                Canvas.SetTop(rv.Root, nEnd.Pos.Y - 19);
            });

        public CancellationToken ResetForExternalScenario(double initialEvFloor, int viewFloor, string banner)
        {
            CancellationToken token = default;
            RunOnUi(() =>
            {
                token = ResetScene(initialEvFloor, viewFloor);
                TxtBanner.Text = banner;
            });
            return token;
        }

        public Task MoveRobotPartialAsync(string robotId, string fromNode, string toNode, double ratio, int durationMs, CancellationToken ct = default)
            => RunOnUiAsync(async () =>
            {
                int? hintFloor = _robots.TryGetValue(robotId, out var existing) ? existing.Floor : null;
                var nStart = ResolveNode(fromNode, hintFloor);
                var nEnd = ResolveNode(toNode, nStart.Floor);

                if (!_robots.TryGetValue(robotId, out var rv))
                {
                    SpawnRobot(robotId, nStart.Id, "MOVING", nStart.Floor);
                    rv = _robots[robotId];
                }

                rv.Floor = nStart.Floor;
                rv.Root.Visibility = rv.Floor == _activeFloor ? Visibility.Visible : Visibility.Collapsed;

                double targetX = nStart.Pos.X + (nEnd.Pos.X - nStart.Pos.X) * ratio;
                double targetY = nStart.Pos.Y + (nEnd.Pos.Y - nStart.Pos.Y) * ratio;

                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < durationMs)
                {
                    ct.ThrowIfCancellationRequested();
                    double t = Math.Clamp((double)sw.ElapsedMilliseconds / durationMs, 0, 1);
                    double x = nStart.Pos.X + (targetX - nStart.Pos.X) * t;
                    double y = nStart.Pos.Y + (targetY - nStart.Pos.Y) * t;
                    rv.Position = new Point(x, y);
                    Canvas.SetLeft(rv.Root, x - 35);
                    Canvas.SetTop(rv.Root, y - 19);
                    await Task.Delay(16, ct);
                }

                rv.Position = new Point(targetX, targetY);
                Canvas.SetLeft(rv.Root, targetX - 35);
                Canvas.SetTop(rv.Root, targetY - 19);
            });

        public Task MoveElevatorFloorAsync(int targetFloor, int durationMs, string? ridingRobotId = null, CancellationToken ct = default)
            => RunOnUiAsync(async () =>
            {
                double startF = _currentEvFloor;
                double endF = targetFloor;
                var sw = Stopwatch.StartNew();

                while (sw.ElapsedMilliseconds < durationMs)
                {
                    ct.ThrowIfCancellationRequested();
                    double t = Math.Clamp((double)sw.ElapsedMilliseconds / durationMs, 0, 1);
                    _currentEvFloor = startF + (endF - startF) * t;
                    UpdateShaftElevatorVisual();
                    await Task.Delay(16, ct);
                }

                _currentEvFloor = endF;
                UpdateShaftElevatorVisual();

                if (ridingRobotId != null && _robots.TryGetValue(ridingRobotId, out var rv))
                {
                    rv.Floor = targetFloor;
                    var cabinNode = ResolveNode("N3_CABIN", targetFloor);
                    rv.Position = cabinNode.Pos;
                    Canvas.SetLeft(rv.Root, cabinNode.Pos.X - 35);
                    Canvas.SetTop(rv.Root, cabinNode.Pos.Y - 19);

                    if (ChkAutoFollow.IsChecked == true && ridingRobotId == "AMR-01")
                        SwitchFloor(targetFloor);
                    else
                        RenderActiveFloorMap();
                }
            });

        // ==================== 5. 내장 복합 시연 핸들러 ====================

        private CancellationToken ResetScene(double initialEvFloor = 8.0, int viewFloor = 1)
        {
            _demoCts?.Cancel();
            _demoCts = new CancellationTokenSource();

            _robots.Clear();
            RobotLayer.Children.Clear();
            _isolatedNodes.Clear();
            _activeBaseRoute = Array.Empty<string>();
            _activeHorizonRoute = Array.Empty<string>();

            _currentEvFloor = initialEvFloor;
            _evState = ElevatorVisualState.Closed;
            _evDetail = $"{initialEvFloor:0}F 대기";
            _isGateOpen = false;
            _gateLabelText = "CLOSED_LOCKED";
            _cctvState = CctvVisualState.Clear;
            _cctvDetail = "CCTV: TTL OK (정상)";
            _corridorMutexOwner = null;

            SwitchFloor(viewFloor);
            return _demoCts.Token;
        }

        private void BtnReset_Click(object sender, RoutedEventArgs e)
        {
            ResetScene(8.0, 1);
            SetBanner("초기화 완료 — 좌측 층 탭을 눌러 1F~8F 레이아웃을 둘러보거나 시연 버튼을 실행하세요.");
        }

        // [풀코스 통합 시연] 1F 게이트 통과 -> 8F 승강기 호출/탑승 -> 5F 자동 전환 -> 협로 포켓 양보 -> N2 우회 -> CCTV 서행 도착
        private async void BtnFullCourse_Click(object sender, RoutedEventArgs e)
        {
            var ct = ResetScene(initialEvFloor: 8.0, viewFloor: 1);
            try
            {
                SpawnRobot("AMR-01", "DOCK_1F", "CARGO:VIP", 1);
                SpawnRobot("AMR-02", "N2", "EMPTY_RET", 5); // 5층에서 반대 방향으로 나올 로봇 미리 배치
                SpawnRobot("AMR-03", "N2", "MOVING", 5);
                SetNodeIsolated("N2", false);

                // 1) 1F 스피드게이트 세션 홀드 통과
                SetVdaRoute(new[] { "DOCK_1F", "N1_LOBBY", "N2_GATE_WAIT" }, new[] { "N2_GATE_WAIT", "GATE_1", "N3_SECURE", "LOBBY_HUB", "N2_WAIT" });
                SetBanner("[1F 로비] AMR-01 화물 적재 출발 → 스피드게이트 직전 대기선(N2_GATE_WAIT)까지 1차 Base 허가");
                await MoveRobotAsync("AMR-01", "DOCK_1F", "N1_LOBBY", 1500, ct);
                await MoveRobotAsync("AMR-01", "N1_LOBBY", "N2_GATE_WAIT", 1500, ct);

                SetSpeedGate(true, "ROBOT_PASS_HOLD");
                SetVdaRoute(new[] { "N2_GATE_WAIT", "GATE_1", "N3_SECURE", "LOBBY_HUB", "N2_WAIT" }, new[] { "N2_WAIT", "N3_CABIN_1F" });
                SetBanner("[1F 게이트 인터록] 로컬 MQTT ROBOT_PASS_HOLD 잠금 완료 → 새치기 플랩 급폐쇄 억제 상태로 통과");
                await MoveRobotAsync("AMR-01", "N2_GATE_WAIT", "GATE_1", 1500, ct);
                await MoveRobotAsync("AMR-01", "GATE_1", "N3_SECURE", 1500, ct);
                SetSpeedGate(false, "CLOSED (IR 감사 OK)");

                // 2) 1F 승강장 대기 + 8F에 있던 엘리베이터 호출(REST 202 -> Webhook)
                SetElevatorState(ElevatorVisualState.Accepted202Moving, "8F→1F 호출 이동");
                SetBanner("[EMS 202 비동기 대기] 승강기 8F→1F 하강 시작(좌측 샤프트 확인) — AMR-01은 N2_WAIT에서 Webhook 대기");
                var moveWaitTask = MoveRobotAlongAsync("AMR-01", new[] { "N3_SECURE", "LOBBY_HUB", "N2_WAIT" }, 500, ct);
                var evDownTask = MoveElevatorFloorAsync(1, 1600, null, ct);
                await Task.WhenAll(moveWaitTask, evDownTask);

                SetElevatorState(ElevatorVisualState.HoldOpen, "1F Webhook + HOLD");
                SetVdaRoute(new[] { "N2_WAIT", "N3_CABIN_1F" });
                SetRobotStatus("AMR-01", "BOARDING");
                SetBanner("[1F 승강기 탑승] 도착 Webhook 수신 & HOLD_OPEN 잠금 확인 → N3_CABIN 진입 허가 연장");
                await MoveRobotAsync("AMR-01", "N2_WAIT", "N3_CABIN_1F", 1500, ct);

                // 3) 1F -> 5F 층간 이동 (도착 시 우측 맵이 5F 오피스로 자동 전환됨)
                SetElevatorState(ElevatorVisualState.Closed, "1F→5F 이송 중");
                SetRobotStatus("AMR-01", "RIDING→5F");
                SetVdaRoute(Array.Empty<string>());
                SetBanner("[층간 수직 이송] lastNodeId == N3_CABIN 안착 검증 완료 → 1F에서 5F 목적층으로 승강 이동 중...");
                await MoveElevatorFloorAsync(5, 1700, "AMR-01", ct);

                // 4) 5F 하차 + 단일 차선 협로 교행 양보 (AMR-02가 POCKET_1으로 회피)
                SetElevatorState(ElevatorVisualState.HoldOpen, "5F 하차 개방");
                SetBanner("[5F 자동 층 전환 & 협로 조우] 맞은편 빈 로봇(AMR-02)을 회피 포켓(POCKET_1)으로 양보시킨 뒤 협로 Mutex 잠금!");
                SetRobotStatus("AMR-02", "YIELD_WAIT");
                await MoveRobotAsync("AMR-02", "CORR_W", "CORR_E", 1500, ct);
                await MoveRobotAsync("AMR-02", "CORR_E", "POCKET_1", 1500, ct);

                // 여기서 N2를 지나던 AMR-03가 실제 전원 단락(LWT)으로 멈춰 서며 길을 막음!
                SetRobotStatus("AMR-03", "POWER_LOSS", isFault: true);
                SetNodeIsolated("N2", true);

                SetCorridorMutex("AMR-01");
                SetVdaRoute(new[] { "N3_CABIN_5F", "N4", "CORR_E", "CORR_W" }, new[] { "CORR_W", "N6", "N5", "ST_501" });
                SetRobotStatus("AMR-01", "VIP_PASS");
                await MoveRobotAsync("AMR-01", "N3_CABIN_5F", "N4", 1500, ct);
                SetElevatorState(ElevatorVisualState.Closed, "5F 복귀 대기");
                await MoveRobotAsync("AMR-01", "N4", "CORR_E", 1500, ct);
                await MoveRobotAsync("AMR-01", "CORR_E", "CORR_W", 1500, ct);
                SetCorridorMutex(null);

                // AMR-01이 협로를 빠져나가자마자 포켓에 있던 AMR-02 본선 복귀
                _ = MoveRobotAlongAsync("AMR-02", new[] { "POCKET_1", "CORR_E", "N4" }, 1500, ct);

                // 5) N2 고장 격리 우회(N6) + 코너 사각지대 CCTV 지연 서행 후 도착
                SetVdaRoute(new[] { "CORR_W", "N6", "N5", "ST_501" });
                SetBanner("[5F 동적 우회] 전방 교차로(N2) 고장 격리 감지 → 남측 우회 복도(CORR_W → N6 → N5)로 경로 재할당");
                await MoveRobotAsync("AMR-01", "CORR_W", "N6", 1500, ct);
                await MoveRobotAsync("AMR-01", "N6", "N5", 1500, ct);

                SetCctvZone(CctvVisualState.StaleTtlSlow, "CCTV: STALE TTL (서행 0.35x)");
                SetRobotStatus("AMR-01", "SLOW_SAFE");
                SetBanner("[5F 사각지대 Fail-Safe] 코너 CCTV 추론 프레임 TTL 지연 감지 → 마지막 구간 안전 서행 진입");
                await MoveRobotAsync("AMR-01", "N5", "ST_501", 1500, ct);

                SetRobotStatus("AMR-01", "DELIVERED");
                SetBanner("풀코스 시연 완료: 1F 보안 게이트 → 8F→1F→5F 승강기 웹훅 연동 → 5F 협로 양보·우회·CCTV 서행 도착!");
            }
            catch (OperationCanceledException) { }
        }

        private async void BtnCorridorYield_Click(object sender, RoutedEventArgs e)
        {
            var ct = ResetScene(initialEvFloor: 5.0, viewFloor: 5);
            try
            {
                SpawnRobot("AMR-01", "N4", "VIP_CARGO", 5);
                SpawnRobot("AMR-02", "CORR_W", "EMPTY_RET", 5);
                SetVdaRoute(new[] { "N4", "CORR_E", "CORR_W", "N2", "N5" });
                SetBanner("[5F 단일차선 협로 조우] 적재 로봇(AMR-01) vs 빈 복귀 로봇(AMR-02) 협로 진입 경합 발생!");
                await Task.Delay(500, ct);

                SetRobotStatus("AMR-02", "YIELD→POCKET");
                SetBanner("[VDA 5050 우선순위 양보] 빈 로봇 AMR-02에 회피 포켓(POCKET_1) 대피 명령 먼저 하달");
                await MoveRobotAsync("AMR-02", "CORR_W", "CORR_E", 550, ct);
                await MoveRobotAsync("AMR-02", "CORR_E", "POCKET_1", 450, ct);
                SetRobotStatus("AMR-02", "HOLD_POCKET");

                SetCorridorMutex("AMR-01");
                SetBanner("[협로 Mutex 잠금] AMR-02 포켓 안착 확인 후 AMR-01 단독 통과 허가(Base 연장)");
                await MoveRobotAlongAsync("AMR-01", new[] { "N4", "CORR_E", "CORR_W", "N2" }, 550, ct);
                SetCorridorMutex(null);

                SetRobotStatus("AMR-02", "RESUME");
                SetBanner("[교행 완료] AMR-01 협로 진출 즉시 Mutex 해제 → 대기 중이던 AMR-02 본선 복귀 주행");
                await MoveRobotAlongAsync("AMR-02", new[] { "POCKET_1", "CORR_E", "N4" }, 500, ct);
                SetRobotStatus("AMR-01", "ARRIVED");
                SetRobotStatus("AMR-02", "ARRIVED");
            }
            catch (OperationCanceledException) { }
        }

        private async void BtnLwtBypass_Click(object sender, RoutedEventArgs e)
        {
            var ct = ResetScene(initialEvFloor: 5.0, viewFloor: 5);
            try
            {
                SpawnRobot("AMR-01", "CORR_W", "MOVING", 5);
                SpawnRobot("AMR-02", "N4", "FOLLOWING", 5);
                SetVdaRoute(new[] { "CORR_W", "N2", "N5", "ST_501" });
                SetBanner("[EX-005 5F 재현] 선행 AMR-01이 중앙 교차로(N2) 점유 진입 중...");

                await MoveRobotAsync("AMR-01", "CORR_W", "N2", 650, ct);
                await MoveRobotAsync("AMR-02", "N4", "CORR_W", 750, ct);

                SetRobotStatus("AMR-01", "POWER_LOSS", isFault: true);
                SetNodeIsolated("N2", true);
                SetBanner("[MQTT LWT 수신] AMR-01 배터리 단락(CONNECTIONBROKEN) → N2 즉시 고장 격리!");
                await Task.Delay(800, ct);

                SetVdaRoute(new[] { "CORR_W", "N6", "N5", "ST_501" });
                SetRobotStatus("AMR-02", "BYPASS_N6");
                SetBanner("[동적 우회 배차] 후속 AMR-02 데드락 대기 없이 남측 우회 복도(CORR_W → N6 → N5)로 즉시 통과");
                await MoveRobotAlongAsync("AMR-02", new[] { "CORR_W", "N6", "N5", "ST_501" }, 650, ct);
                SetRobotStatus("AMR-02", "COMPLETED");
            }
            catch (OperationCanceledException) { }
        }

        private async Task MoveRobotAlongAsync(string robotId, IReadOnlyList<string> path, int stepMs, CancellationToken ct)
        {
            for (int i = 0; i < path.Count - 1; i++)
                await MoveRobotAsync(robotId, path[i], path[i + 1], stepMs, ct);
        }

    }
}