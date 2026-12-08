using llcom.LuaEnv;
using llcom.Tools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Timers;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using WebSocketSharp;

namespace llcom.Pages
{
    /// <summary>
    /// tcpTest.xaml 的交互逻辑
    /// </summary>
    [PropertyChanged.AddINotifyPropertyChangedInterface]
    public partial class tcpTest : Page
    {
        public tcpTest()
        {
            InitializeComponent();
        }

        public WebSocket ws = new WebSocket("wss://gps.openluat.com/netlab/ws/netlab");
        public WebSocket wsV6 = new WebSocket("wss://netlab.luatos.org/ws/netlab");
        ObservableCollection<string> clients = new ObservableCollection<string>();
        /// <summary>
        /// 当前翻开着的那个服务端会话，发数据、关端口都走它
        /// </summary>
        private WebSocket activeSocket = null;

        /// <summary>
        /// 连接状态
        /// </summary>
        public bool IsConnected { get; set; } = false;
        public bool HexMode { get; set; } = false;
        public string Address { get; set; } = "loading...";
        public string AddressV6 { get; set; } = "loading...";
        public string ConnectionType { get; set; } = "unknow";

        private static bool loaded = false;
        private void Page_Loaded(object sender, RoutedEventArgs e)
        {
            if (loaded)
                return;
            loaded = true;
            //绑定
            MainGrid.DataContext = this;
            ClientList.ItemsSource = clients;
            //心跳，同一时刻只会有一个会话活着
            Timer heartbeat = new Timer();
            heartbeat.Interval = 30000;
            heartbeat.AutoReset = true;
            heartbeat.Elapsed += (ss, ee) =>
            {
                //IsAlive 是真发 ping 再等 pong，没回包就阻塞到超时，这里只读状态
                try { if (IsConnected && ws.ReadyState == WebSocketState.Open) ws.Send("{}"); } catch { }
                try { if (IsConnected && wsV6.ReadyState == WebSocketState.Open) wsV6.Send("{}"); } catch { }
            };

            //允许所有tls协议版本
            var tlsAll = 
                System.Security.Authentication.SslProtocols.Ssl2 | 
                System.Security.Authentication.SslProtocols.Ssl3 |
                System.Security.Authentication.SslProtocols.Tls | 
                System.Security.Authentication.SslProtocols.Tls11 | 
                System.Security.Authentication.SslProtocols.Tls12;
            ws.SslConfiguration.EnabledSslProtocols = tlsAll;
            wsV6.SslConfiguration.EnabledSslProtocols = tlsAll;

            //ws事件
            ws.OnOpen += (ss, ee) => { activeSocket = ws; IsConnected = true; heartbeat.Start(); this.Dispatcher.Invoke(() => { clients.Clear(); }); };
            wsV6.OnOpen += (ss, ee) => { activeSocket = wsV6; IsConnected = true; heartbeat.Start(); this.Dispatcher.Invoke(() => { clients.Clear(); }); };
            ws.OnClose += (ss, ee) => { IsConnected = false; heartbeat.Stop(); this.Dispatcher.Invoke(() => { clients.Clear(); }); };
            wsV6.OnClose += (ss, ee) => { IsConnected = false; heartbeat.Stop(); this.Dispatcher.Invoke(() => { clients.Clear(); }); };
            ws.OnMessage += (ss, ee) => { if (!ee.IsPing) HandleMessage(ee.Data, false); };
            wsV6.OnMessage += (ss, ee) => { if (!ee.IsPing) HandleMessage(ee.Data, true); };

            ws.OnError += (ss, ee) =>
            {
                ShowData($"📢 Create failed :{ee.Message}");
            };
            wsV6.OnError += (ss, ee) =>
            {
                ShowData($"📢 Create failed :{ee.Message}");
            };

            //适配一下通用通道
            LuaApis.SendChannelsRegister("netlab", (_, t) =>
            {
                if (IsConnected && t != null)
                {
                    return Send(
                        Tools.Global.Byte2Hex(t.Get<byte[]>("data")),
                        true,
                        t.Get<string>("client")
                        );
                }
                else
                    return false;
            });
        }


        /// <summary>
        /// 处理服务端推上来的 json，ipv6 表示这次连的是 netlab.luatos.org 那台
        /// </summary>
        private void HandleMessage(string raw, bool ipv6)
        {
            Debug.WriteLine(raw);
            try
            {
                JObject o = (JObject)JsonConvert.DeserializeObject(raw);
                switch ((string)o["action"])
                {
                    case "port":
                        //新服务器会带回 type（tcp/udp/tls），老服务器没有这个字段
                        string portType = (string)o["type"] ?? ConnectionType;
                        ConnectionType = portType;
                        if (ipv6)
                        {
                            Address = $"{portType}://152.70.80.204:{o["port"]}";
                            AddressV6 = $"{portType}://[2603:c023:1:5fcc:c028:8ed:49a7:6e08]:{o["port"]}";
                        }
                        else
                        {
                            Address = $"{portType}://115.120.239.161:{o["port"]}";
                            AddressV6 = "not support ipv6";
                        }
                        ShowData($"📢 Created a {portType} server.");
                        break;
                    case "port_closed":
                        Address = "loading...";
                        AddressV6 = "loading...";
                        ShowData($"📢 Server closed.");
                        break;
                    case "client":
                    case "connected":
                        ShowData($"✔ [{o["client"]}]{o["addr"]} connected.");
                        this.Dispatcher.Invoke(new Action(delegate
                        {
                            clients.Add((string)o["client"]);
                            if (ClientList.Text.Length == 0)
                                ClientList.Text = (string)o["client"];
                        }));
                        //适配一下通用通道
                        LuaApis.SendChannelsReceived("netlab",
                            new
                            {
                                client = "connected",
                                data = (string)o["client"],
                            });
                        break;
                    case "closed":
                        ShowData($"❌ [{o["client"]}] disconnected.");
                        this.Dispatcher.Invoke(new Action(delegate
                        {
                            clients.Remove((string)o["client"]);
                            if (ClientList.Text.Length == 0 && clients.Count > 0)
                                ClientList.Text = clients[0];
                        }));
                        //适配一下通用通道
                        LuaApis.SendChannelsReceived("netlab",
                            new
                            {
                                client = "disconnected",
                                data = (string)o["client"],
                            });
                        break;
                    case "data":
                        string data = (string)o["data"];
                        byte[] buff = (bool)o["hex"] ? Global.Hex2Byte(data) : Global.GetEncoding().GetBytes(data);
                        ShowData($" → receive from [{o["client"]}]", buff);
                        //适配一下通用通道
                        LuaApis.SendChannelsReceived("netlab",
                            new
                            {
                                client = (string)o["client"],
                                data = buff,
                            });
                        break;
                    case "error":
                        ShowData($"❔ error:{o["msg"]}");
                        break;
                    default:
                        break;
                }
            }
            catch
            {
                //先不管错误
            }
        }

        private void ShowData(string title, byte[] data = null, bool send = false)
        {
            Tools.Logger.ShowDataRaw(new Tools.DataShowRaw
            {
                title = $"🚀 public socket server: {title}",
                data = data ?? new byte[0],
                color = send ? Brushes.DarkRed : Brushes.DarkGreen,
            });
        }

        public bool connecting { get; set; } = false;
        /// <summary>
        /// 关掉一个服务端会话，方便紧接着重连
        /// </summary>
        /// <remarks>
        /// 不能用 IsAlive 判断：它是真发一个 ping 再等 pong（等不到就耗到 WaitTime），
        /// 在 UI 线程上就是白僵好几秒。ReadyState 只是个字段，读它不阻塞。
        /// Close() 自己会等 close 帧、超时后强制释放并把状态置为 Closed。
        /// </remarks>
        private static void CloseSocket(WebSocket sock)
        {
            if (sock == null || sock.ReadyState == WebSocketState.Closed)
                return;
            try { sock.Close(); } catch { }
        }
        /// <summary>
        /// 当前活着的那个会话，一个都没有就返回 null
        /// </summary>
        private WebSocket ActiveSocket
        {
            get
            {
                if (activeSocket != null && activeSocket.ReadyState == WebSocketState.Open)
                    return activeSocket;
                if (ws.ReadyState == WebSocketState.Open)
                    return ws;
                if (wsV6.ReadyState == WebSocketState.Open)
                    return wsV6;
                return null;
            }
        }
        /// <summary>
        /// 连上公共服务端并申请一个端口
        /// </summary>
        /// <param name="ctype">显示用的类型名（tcp/udp/tls/ssl）</param>
        /// <param name="stype">真正发给服务端的类型名，不填就用 ctype</param>
        /// <param name="ipv6">true 表示连 netlab.luatos.org 那台（支持 ipv6、支持 udp 和 tls）</param>
        private async void ConnectWebSocket(string ctype, string stype = null, bool ipv6 = false)
        {
            if (connecting || closing)
                return;
            connecting = true;
            ShowData($"📢 Server is creating...");
            await Task.Run(() =>
            {
                WebSocket sock = ipv6 ? wsV6 : ws;
                WebSocket other = ipv6 ? ws : wsV6;
                try
                {
                    //同一时刻只留一台服务器连着，免得发数据发到另一台上
                    CloseSocket(other);
                    //老服务器不支持在同一会话里换端口，统一断开再连
                    CloseSocket(sock);
                    ConnectionType = ctype;
                    sock.Connect();
                    sock.Send(JsonConvert.SerializeObject(new
                    {
                        action = "newp",
                        type = stype ?? ctype,
                    }));
                }
                catch (Exception e)
                {
                    //ShowData($"📢 Create failed, {e.Message}");
                }
            });
            connecting = false;
        }

        private void CreateTcpButton_Click(object sender, RoutedEventArgs e)
        {
            ConnectWebSocket("tcp");
        }

        private void CreateUdpButton_Click(object sender, RoutedEventArgs e)
        {
            ConnectWebSocket("udp");
        }

        private void CreateTcpSSLButton_OnClick(object sender, RoutedEventArgs e)
        {
            ConnectWebSocket("ssl","ssl-tcp");
        }

        private bool closing = false;
        /// <summary>
        /// 断开要等关闭握手，最坏要几秒，扔后台去跑，界面不能卡
        /// </summary>
        private async void DisconnectButton_Click(object sender, RoutedEventArgs e)
        {
            //关没关完之前不许再起新会话，否则旧会话的关闭会把新会话一起弄掉
            if (closing)
                return;
            if (connecting)
            {
                ShowData($"📢 Still connecting, try again after it finishes.");
                return;
            }
            closing = true;
            try
            {
                WebSocket sock = ActiveSocket;
                //只动地址给个反馈，IsConnected 等真关了再置位，
                //不然创建按钮会先弹出来、可以在关闭途中重新连接
                Address = "loading...";
                AddressV6 = "loading...";
                if (sock != null)
                    await Task.Run(() => CloseSocket(sock));
                IsConnected = false;
                ShowData($"📢 Server closed.");
            }
            catch (Exception ee)
            {
                Tools.MessageBox.Show(ee.Message);
            }
            finally
            {
                closing = false;
            }
        }

        private void SendDataButton_Click(object sender, RoutedEventArgs e)
        {
            if (!IsConnected || ClientList.Text.Length == 0)
                return;
            Send(toSendDataTextBox.Text,HexMode, ClientList.Text);
        }

        private bool Send(string data, bool isHex, string client)
        {
            try
            {
                WebSocket sock = ActiveSocket;
                if (sock == null)
                {
                    ShowData($"sent error: not connected");
                    return false;
                }
                sock.Send(JsonConvert.SerializeObject(new
                {
                    action = "sendc",
                    data,
                    hex = isHex,
                    client,
                }));
                ShowData($" ← send to [{client}]",
                    isHex ? Global.Hex2Byte(data) : Global.GetEncoding().GetBytes(data),
                    true);
                return true;
            }
            catch (Exception ee)
            {
                ShowData($"sent error: {ee.Message}");
                return false;
            }
        }

        private void KickClientButton_Click(object sender, RoutedEventArgs e)
        {
            if (!IsConnected || ClientList.Text.Length == 0)
                return;
            try
            {
                WebSocket sock = ActiveSocket;
                if (sock == null)
                    return;
                sock.Send(JsonConvert.SerializeObject(new
                {
                    action = "closec",
                    client = ClientList.Text,
                }));
            }
            catch (Exception ee)
            {
                Tools.MessageBox.Show(ee.Message);
            }
        }

        private void CreateTcpIpv6Button_Click(object sender, RoutedEventArgs e)
        {
            ConnectWebSocket("tcp", "tcp", true);
        }

        private void CreateUdpIpv6Button_Click(object sender, RoutedEventArgs e)
        {
            ConnectWebSocket("udp", "udp", true);
        }

        private void CreateTlsIpv6Button_Click(object sender, RoutedEventArgs e)
        {
            ConnectWebSocket("tls", "tls", true);
        }
    }
}
