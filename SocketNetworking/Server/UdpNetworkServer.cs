using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using SocketNetworking.Client;
using SocketNetworking.Misc;
using SocketNetworking.Shared;
using SocketNetworking.Shared.Events;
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

        protected override void ServerStartThread()
        {
            Log.GlobalInfo("Server starting...");
            Log.GlobalInfo($"Listening on {Config.BindIP}:{Config.Port}");
            int counter = 0;
            IPEndPoint listener = new IPEndPoint(IPAddress.Any, Config.Port);
            UdpClient udpClient = new UdpClient(listener);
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
                if (!_udpClients.ContainsKey(remoteIpEndPoint))
                {
                    InitialConnectionDatagram datagram = new InitialConnectionDatagram();
                    ByteReader reader = datagram.Deserialize(receive);
                    UdpTransport transport = new UdpTransport
                    {
                        UdpClient = udpClient
                    };
                    transport.SetupForServerUse(remoteIpEndPoint, MyEndPoint);
                    switch (datagram.ConnectionMode)
                    {
                        case InitialConnectionDatagram.Mode.Client:
                            Log.GlobalInfo($"Connecting client {counter} from {remoteIpEndPoint.Address}:{remoteIpEndPoint.Port}");
                            NetworkClient client = (NetworkClient)Activator.CreateInstance(ClientType);
                            client.InitRemoteClient(counter, transport);
                            OnClientConnected(client).Wait();
                            _udpClients.Add(remoteIpEndPoint, client as UdpNetworkClient);
                            break;
                        case InitialConnectionDatagram.Mode.Channel:
                            ChannelIdentity identity = new ChannelIdentity();
                            identity.Deserialize(receive.Skip(datagram.GetLength()).ToArray());
                            OnChannelConnected(transport, datagram, identity).Wait();
                            break;
                    }
                }
                else
                {
                    UdpNetworkClient client = _udpClients[remoteIpEndPoint];
                    UdpTransport transport = client.UdpTransport;
                    transport.ServerReceive(receive, remoteIpEndPoint);
                }
            }
            Log.GlobalInfo("Shutting down!");
            return;
        }
    }
}
