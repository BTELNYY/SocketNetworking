using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using SocketNetworking.Client;
using SocketNetworking.Shared.Serialization;
using SocketNetworking.Shared.Streams;
using SocketNetworking.Shared.Transports;

namespace SocketNetworking.Server
{
    public class TcpNetworkServer : NetworkServer
    {
        public override void StartServer()
        {
            if (Config.CertificatePath == "")
            {
                Log.Info("No SSL Certificate found, ignoring.");
            }
            else
            {
                Log.Info($"Found an SSL Certificate: {Config.CertificatePath}, Checking.");
                if (!File.Exists(Config.CertificatePath))
                {
                    Log.Warning($"Certificate couldn't be loaded: '{Config.CertificatePath}' is not found.");
                }
                else
                {
                    X509Certificate cert = new X509Certificate(Config.CertificatePath, Config.CertificatePassword);
                    if (cert == null)
                    {
                        Log.Warning("Certificate couldn't be loaded.");
                    }
                    else
                    {
                        Config.Certificate = cert;
                    }
                }
            }
            base.StartServer();
        }

        public override void StopServer()
        {
            _tcpListener.Stop();
            base.StopServer();
        }

        private TcpListener _tcpListener;

        private readonly object _counterLock = new object();

        protected override void ServerStartThread()
        {
            Log.Info("Server starting...");
            _tcpListener = new TcpListener(IPAddress.Parse(Config.BindIP), Config.Port);
            _tcpListener.Start();
            Log.Info("Socket Started.");
            Log.Info($"Listening on {Config.BindIP}:{Config.Port}");
            int counter = 0;
            _serverState = ServerState.Ready;
            InvokeServerReady();
            _ = Task.Run(async () =>
            {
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
                    _ = Task.Run(async () =>
                    {
                        TcpTransport tcpTransport = new TcpTransport(socket);
                        try
                        {
                            IPEndPoint remoteIpEndPoint = socket.Client.RemoteEndPoint as IPEndPoint;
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
                                    TcpNetworkClient client = (TcpNetworkClient)Activator.CreateInstance(ClientType);
                                    lock (_counterLock)
                                    {
                                        counter++;
                                        Log.Info($"Connecting client {counter} from {remoteIpEndPoint.Address}:{remoteIpEndPoint.Port}");
                                        client.InitRemoteClient(counter, tcpTransport);
                                    }
                                    await OnClientConnected(client);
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
                Log.Info("Shutting down!");
                _tcpListener.Stop();
            });
        }
    }
}
