using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using SocketNetworking.Client;
using SocketNetworking.Shared.Serialization;
using SocketNetworking.Shared.Streams;
using SocketNetworking.Shared.Transports;

namespace SocketNetworking.Server
{
    /// <summary>
    /// The <see cref="MixedNetworkServer"/> class provides a server implementation to allow <see cref="MixedNetworkClient"/>s to use <see cref="TcpTransport"/>s and <see cref="UdpTransport"/>s to communicate with the server.
    /// </summary>
    public class MixedNetworkServer : TcpNetworkServer
    {
        private static readonly List<MixedNetworkClient> mixedNetworkClients = new List<MixedNetworkClient>();

        /// <summary>
        /// List of <see cref="MixedNetworkClient"/>s who have connected via TCP, but are still not connected via UDP.
        /// </summary>
        protected List<MixedNetworkClient> _awaitingUDPConnection = mixedNetworkClients;

        /// <summary>
        /// List of <see cref="MixedNetworkClient"/>s matched to their <see cref="IPEndPoint"/>.
        /// </summary>
        protected Dictionary<IPEndPoint, MixedNetworkClient> _udpClients = new Dictionary<IPEndPoint, MixedNetworkClient>();

        /// <summary>
        /// <see cref="Thread"/> responsible for reading UDP packets.
        /// </summary>
        protected Thread UdpReader;

        /// <summary>
        /// The local machines <see cref="IPEndPoint"/> with the <see cref="NetworkServerConfig.Port"/> as the port.
        /// </summary>
        public static IPEndPoint MyEndPoint
        {
            get
            {
                return new IPEndPoint(Dns.GetHostEntry(Dns.GetHostName()).AddressList.First(), Config.Port);
            }
        }

        public override void StopServer()
        {
            _tcpListener.Stop();
            _udpListener.Close();
            base.StopServer();
            UdpReader.Join();
        }

        private TcpListener _tcpListener;

        private readonly object _counterLock = new object();

        protected override void ServerStartThread()
        {
            ClientDisconnected += (dcClient) =>
            {
                lock (ClientLock)
                {
                    IPEndPoint client = _udpClients.FirstOrDefault(x => x.Value == dcClient).Key;
                    if (client == default)
                    {
                        return;
                    }
                    _udpClients.Remove(client);
                }
            };
            Log.Info("Server starting...");
            _tcpListener = new TcpListener(IPAddress.Parse(Config.BindIP), Config.Port);
            try
            {
                _tcpListener.Start();
            }
            catch (Exception ex)
            {
                Log.Error("Failed to start TCP Socket: " + ex.ToString());
                return;
            }
            Log.Info("Mixed Server Started.");
            Log.Info($"Listening on {Config.BindIP}:{Config.Port} (TCP)");
            UdpReader = new Thread(AcceptUDP);
            UdpReader.Start();
            int counter = 0;
            _serverState = ServerState.Ready;
            InvokeServerReady();
            Task.Run(async () =>
            {
                while (true)
                {
                    if (_isShuttingDown)
                    {
                        Log.Info("Shutting down!");
                        break;
                    }
                    if (!ShouldAcceptConnections)
                    {
                        continue;
                    }
                    TcpClient socket = await _tcpListener.AcceptTcpClientAsync();
                    if (!ShouldAcceptConnections)
                    {
                        socket.Close();
                        continue;
                    }
                    if (Clients.Count >= Config.MaximumClients)
                    {
                        Log.Info("Rejected a client because the server is full.");
                        socket.Close();
                        continue;
                    }
                    else
                    {
                        Log.Debug($"New socket connected! " + socket.Client.RemoteEndPoint);
                    }
                    TcpTransport tcpTransport = new TcpTransport(socket);
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            InitialConnectionDatagram datagram = new InitialConnectionDatagram();
                            byte[] buff = new byte[datagram.GetLength()];
#if NET8_0_OR_GREATER
                            await socket.GetStream().ReadAsync(buff.AsMemory(0, datagram.GetLength()));
#endif
#if !NET8_0_OR_GREATER
                            await socket.GetStream().ReadAsync(buff, 0, buff.Length);
#endif
                            ByteReader reader = datagram.Deserialize(buff);
                            switch (datagram.ConnectionMode)
                            {
                                case InitialConnectionDatagram.Mode.Client:
                                    IPEndPoint remoteIpEndPoint = socket.Client.RemoteEndPoint as IPEndPoint;
                                    MixedNetworkClient client = (MixedNetworkClient)Activator.CreateInstance(ClientType);
                                    lock (_counterLock)
                                    {
                                        counter++;
                                        Log.Info($"Connecting client {counter} from {remoteIpEndPoint.Address}:{remoteIpEndPoint.Port} on TCP.");
                                        client.InitRemoteClient(counter, tcpTransport);
                                    }
                                    await OnClientConnected(client, x =>
                                    {
                                        if (_awaitingUDPConnection.Contains(x))
                                        {
                                            x.Disconnect("Failed to establish a UDP connection in time.");
                                        }
                                    });
                                    _awaitingUDPConnection.Add(client);
                                    break;
                                case InitialConnectionDatagram.Mode.Channel:
                                    ChannelIdentity identity = new ChannelIdentity();
                                    byte[] channelIdent = new byte[identity.GetLength()];
#if NET8_0_OR_GREATER
                                    await socket.GetStream().ReadAsync(channelIdent.AsMemory(0, identity.GetLength()));
#endif
#if !NET8_0_OR_GREATER
                                    await socket.GetStream().ReadAsync(channelIdent, 0, channelIdent.Length);
#endif
                                    identity.Deserialize(channelIdent);
                                    await OnChannelConnected(tcpTransport, datagram, identity);
                                    break;
                            }
                        }
                        catch (Exception ex)
                        {
                            Log.Error($"Error when connecting {tcpTransport.Peer}: {ex}");
                        }
                    });
                }
            }).Wait();
            Log.Info("Shutting down!");
            _tcpListener.Stop();
        }

        private UdpClient _udpListener;

        private void AcceptUDP()
        {
            Log.Info("UDP Server starting...");
            Log.Info($"Listening on {Config.BindIP}:{Config.Port} (UDP)");
            IPEndPoint listener = new IPEndPoint(IPAddress.Parse(Config.BindIP), Config.Port);
            _udpListener = new UdpClient();
            _udpListener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _udpListener.Client.Bind(listener);
            _serverState = ServerState.Ready;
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
                Task.Run(async () =>
                {
                    try
                    {
                        var data = await _udpListener.ReceiveAsync();
                        byte[] recieve = data.Buffer;
                        IPEndPoint remoteIpEndPoint = data.RemoteEndPoint;
                        if (!_udpClients.TryGetValue(remoteIpEndPoint, out MixedNetworkClient d_client))
                        {
                            UdpTransport udpTransport = new UdpTransport();
                            udpTransport.SetupForServerUse(remoteIpEndPoint, new IPEndPoint(IPAddress.Parse(Config.BindIP), Config.Port));
                            InitialConnectionDatagram conDatagram = new InitialConnectionDatagram();
                            UDPConnectionDatagram udpDatagram = new UDPConnectionDatagram();
                            if (recieve.Length == udpDatagram.GetLength())
                            {
                                udpDatagram.Deserialize(recieve);
                                Log.Info($"Connecting client {udpDatagram.ClientId} from {remoteIpEndPoint.Address}:{remoteIpEndPoint.Port} on UDP.");
                                MixedNetworkClient client = _awaitingUDPConnection.Find(x => x.InitialUDPKey == udpDatagram.PassKey && x.ClientID == udpDatagram.ClientId);
                                if (client == default(NetworkClient))
                                {
                                    Log.Error($"There was an error finding the client with NetID: {udpDatagram.ClientId} and Passkey: {udpDatagram.PassKey}");
                                    return;
                                }
                                client.UdpTransport = udpTransport;
                                lock (ClientLock)
                                {
                                    _udpClients.Add(remoteIpEndPoint, client);
                                }
                                //Dont read the first message since its not actually a packet, and just the client ID and the passkey.
                                _awaitingUDPConnection.Remove(client);
                            }
                            else if (recieve.Length > conDatagram.GetLength())
                            {
                                ByteReader reader = conDatagram.Deserialize(recieve);
                                if (conDatagram.ConnectionMode != InitialConnectionDatagram.Mode.Channel)
                                {
                                    Log.Error($"{remoteIpEndPoint} connected and sent client connection datagram.");
                                    udpTransport.Close();
                                }
                                else
                                {
                                    ChannelIdentity identity = new ChannelIdentity();
                                    identity.Deserialize(recieve.Skip(conDatagram.GetLength()).ToArray());
                                    await OnChannelConnected(udpTransport, conDatagram, identity);
                                }
                            }
                        }
                        else
                        {
                            Log.Error($"Receiving traffic from {remoteIpEndPoint} which should be handled by the UDP Transport of that client.");
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Error("UDP Client Listener Error: \n" + ex.ToString());
                        if (_udpClients.TryGetValue(listener, out MixedNetworkClient client))
                        {
                            if (client.UDPFailures > 5)
                            {
                                if (!client.IsConnected || !client.UdpTransport.IsConnected)
                                {
                                    lock (ClientLock)
                                    {
                                        _udpClients.Remove(listener);
                                    }
                                }
                                client.Disconnect("UDP errors reached limit, You have failed to transmit valid packets.");
                                return;
                            }
                            client.UDPFailures++;
                        }
                        else
                        {
                            Log.Debug(listener.ToString());
                        }
                    }
                }).Wait();
            }
            Log.Info("Shutting down UDP Server!");
            _udpListener.Dispose();
            return;
        }
    }
}
