using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using SocketNetworking.Client;
using SocketNetworking.Shared.Serialization;
using SocketNetworking.Shared.Streams;
using SocketNetworking.Shared.Transports;

namespace SocketNetworking.Server
{
    public class UdpNetworkServer : NetworkServer
    {
        protected Dictionary<IPEndPoint, UdpNetworkClient> _udpClients = new Dictionary<IPEndPoint, UdpNetworkClient>();

        public static IPEndPoint MyEndPoint
        {
            get
            {
                return new IPEndPoint(Dns.GetHostEntry(Dns.GetHostName()).AddressList.First(), Config.Port);
            }
        }

        private readonly object _counterLock = new object();

        protected override void ServerStartThread()
        {
            Log.GlobalInfo("Server starting...");
            Log.GlobalInfo($"Listening on {Config.BindIP}:{Config.Port}");
            int counter = 0;
            IPEndPoint listener = new IPEndPoint(IPAddress.Parse(Config.BindIP), Config.Port);
            UdpClient udpClient = new UdpClient();
            udpClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udpClient.Client.Bind(listener);
            _serverState = ServerState.Ready;
            InvokeServerReady();
            while (true)
            {
                if (_isShuttingDown)
                {
                    break;
                }
                if (!ShouldAcceptConnections)
                {
                    continue;
                }
                if (Clients.Count >= Config.MaximumClients)
                {
                    continue;
                }
                byte[] receive = udpClient.Receive(ref listener);
                IPEndPoint remoteIpEndPoint = listener;
                if (!_udpClients.TryGetValue(remoteIpEndPoint, out UdpNetworkClient client))
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            InitialConnectionDatagram datagram = new InitialConnectionDatagram();
                            ByteReader reader = datagram.Deserialize(receive);
                            UdpTransport transport = new UdpTransport();
                            transport.SetupForServerUse(remoteIpEndPoint, new IPEndPoint(IPAddress.Parse(Config.BindIP), Config.Port));
                            switch (datagram.ConnectionMode)
                            {
                                case InitialConnectionDatagram.Mode.Client:
                                    lock (_counterLock)
                                    {
                                        counter++;
                                        Log.GlobalInfo($"Connecting client {counter} from {remoteIpEndPoint.Address}:{remoteIpEndPoint.Port}");
                                        NetworkClient newClient = (NetworkClient)Activator.CreateInstance(ClientType);
                                        newClient.InitRemoteClient(counter, transport);
                                    }
                                    await OnClientConnected(client);
                                    _udpClients.Add(remoteIpEndPoint, client as UdpNetworkClient);
                                    break;
                                case InitialConnectionDatagram.Mode.Channel:
                                    ChannelIdentity identity = new ChannelIdentity();
                                    identity.Deserialize(receive.Skip(datagram.GetLength()).ToArray());
                                    await OnChannelConnected(transport, datagram, identity);
                                    break;
                            }
                        }
                        catch (Exception ex)
                        {
                            Log.Error($"Error when accepting client or stream from {remoteIpEndPoint}: {ex}");
                        }
                    });
                }
                else
                {
                    Log.Error($"Receiving traffic from {remoteIpEndPoint} which should be handled by the UDP Transport of that client.");
                }
            }
            Log.GlobalInfo("Shutting down!");
            return;
        }
    }
}
