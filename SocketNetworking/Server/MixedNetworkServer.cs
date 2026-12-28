using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using SocketNetworking.Client;
using SocketNetworking.Misc;
using SocketNetworking.Shared;
using SocketNetworking.Shared.Events;
using SocketNetworking.Shared.Serialization;
using SocketNetworking.Shared.Transports;

namespace SocketNetworking.Server
{
    /// <summary>
    /// The <see cref="MixedNetworkServer"/> class provides a server implementation to allow <see cref="MixedNetworkClient"/>s to use <see cref="TcpTransport"/>s and <see cref="UdpTransport"/>s to communicate with the server.
    /// </summary>
    public class MixedNetworkServer : TcpNetworkServer
    {
        /// <summary>
        /// List of <see cref="MixedNetworkClient"/>s who have connected via TCP, but are still not connected via UDP.
        /// </summary>
        protected List<MixedNetworkClient> _awaitingUDPConnection = new List<MixedNetworkClient>();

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
            TcpListener serverSocket = new TcpListener(IPAddress.Parse(Config.BindIP), Config.Port);
            try
            {
                serverSocket.Start();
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
                TcpClient socket = serverSocket.AcceptTcpClient();
                if (!ShouldAcceptConnections)
                {
                    socket.Close();
                    continue;
                }
                if (Clients.Count >= Config.MaximumClients)
                {
                    //Do not accept.
                    Log.Info("Rejected a client because the server is full.");
                    socket.Close();
                    continue;
                }
                else
                {
                    Log.Debug($"New socket connected! " + socket.Client.RemoteEndPoint);
                }
                _ = Task.Run(() =>
                {
                    InitialConnectionDatagram datagram = new InitialConnectionDatagram();
                    byte[] buff = new byte[datagram.GetLength()];
                    socket.GetStream().Read(buff, 0, datagram.GetLength());
                    datagram.Deserialize(buff);
                    IPEndPoint remoteIpEndPoint = socket.Client.RemoteEndPoint as IPEndPoint;
                    Log.Info($"Connecting client {counter} from {remoteIpEndPoint.Address}:{remoteIpEndPoint.Port} on TCP.");
                    MixedNetworkClient client = (MixedNetworkClient)Activator.CreateInstance(ClientType);
                    Log.Debug("Client created");
                    TcpTransport tcpTransport = new TcpTransport(socket);
                    client.InitRemoteClient(counter, tcpTransport);
                    Log.Debug("Client initted");
                    AddClient(client, counter);
                    Log.Debug("Client added");
                    _awaitingUDPConnection.Add(client);
                    Log.Debug("Client awaiting UDP.");
                    InvokeClientConnected(client);
                    ClientConnectRequest disconnect = AcceptClient(client);
                    if (!disconnect.Accepted)
                    {
                        Log.Info("Rejected Client Connection with reason: " + disconnect.Message);
                        client.Disconnect(disconnect.Message);
                        socket?.Close();
                        return;
                    }
                    CallbackTimer<MixedNetworkClient> callback = new CallbackTimer<MixedNetworkClient>((x) =>
                    {
                        if (x == null)
                        {
                            return;
                        }
                        if (_awaitingUDPConnection.Contains(x))
                        {
                            x.Disconnect("Failed to Establish UDP in time.");
                        }
                        if (x.CurrentConnectionState != ConnectionState.Connected)
                        {
                            x.Disconnect("Failed to handshake in time.");
                        }
                    }, client, Config.HandshakeTime, x => true, (x) =>
                    {
                        if (x == null)
                        {
                            return false;
                        }
                        if (!_awaitingUDPConnection.Contains(x))
                        {
                            return false;
                        }
                        return true;
                    });
                    callback.Start();
                });
                counter++;
            }
            Log.Info("Shutting down!");
            serverSocket.Stop();
        }

        void AcceptUDP()
        {
            Log.Info("UDP Server starting...");
            Log.Info($"Listening on {Config.BindIP}:{Config.Port} (UDP)");
            IPEndPoint listener = new IPEndPoint(IPAddress.Any, Config.Port);
            UdpClient udpClient = new UdpClient(listener);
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
                try
                {
                    byte[] recieve = udpClient.Receive(ref listener);
                    IPEndPoint remoteIpEndPoint = listener;
                    if (!_udpClients.ContainsKey(remoteIpEndPoint))
                    {
                        ByteReader reader = new ByteReader(recieve);
                        int netId = reader.ReadInt();
                        int passKey = reader.ReadInt();
                        Log.Info($"Connecting client {netId} from {remoteIpEndPoint.Address}:{remoteIpEndPoint.Port} on UDP.");
                        MixedNetworkClient client = _awaitingUDPConnection.Find(x => x.InitialUDPKey == passKey && x.ClientID == netId);
                        if (client == default(NetworkClient))
                        {
                            Log.Error($"There was an error finding the client with NetID: {netId} and Passkey: {passKey}");
                            continue;
                        }
                        client.UdpTransport = new UdpTransport();
                        client.UdpTransport.UdpClient = udpClient;
                        client.UdpTransport.SetupForServerUse(remoteIpEndPoint, MyEndPoint);
                        lock (ClientLock)
                        {
                            _udpClients.Add(remoteIpEndPoint, client);
                        }
                        //Dont read the first message since its not actually a packet, and just the client ID and the passkey.
                        _awaitingUDPConnection.Remove(client);
                    }
                    else
                    {
                        MixedNetworkClient client = _udpClients[remoteIpEndPoint];
                        client.UDPFailures = 0;
                        client.UdpTransport.ServerReceive(recieve, remoteIpEndPoint);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("UDP Client Listener Error: \n" + ex.ToString());
                    if (_udpClients.ContainsKey(listener))
                    {
                        MixedNetworkClient client = _udpClients[listener];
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
                            continue;
                        }
                        client.UDPFailures++;
                    }
                    else
                    {
                        Log.Debug(listener.ToString());
                    }
                    continue;
                }
            }
            Log.Info("Shutting down UDP Server!");
            udpClient.Dispose();
            return;
        }
    }
}
