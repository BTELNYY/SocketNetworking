#if NET8_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Quic;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using SocketNetworking.Client;
using SocketNetworking.Misc;
using SocketNetworking.Shared;
using SocketNetworking.Shared.Events;
using SocketNetworking.Shared.Serialization;
using SocketNetworking.Shared.Streams;
using SocketNetworking.Shared.Transports;

namespace SocketNetworking.Server
{
    [RequiresPreviewFeatures]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("macOS")]
    public class QuicNetworkServer : NetworkServer
    {
        public override void StartServer()
        {
            base.StartServer();
        }

        private QuicListener _listener;

        /// <summary>
        /// Server authentication options to be used.
        /// </summary>
        public SslServerAuthenticationOptions ServerAuthenticationOptions { get; set; }

        /// <summary>
        /// QUIC Server connection options
        /// </summary>
        public QuicServerConnectionOptions ConnectionOptions { get; set; } = new QuicServerConnectionOptions();

        protected override bool Validate()
        {
            if (Config.Certificate == null && Config.CertificatePath == "")
            {
                Log.Error("QUIC Requires a certificate.");
                return false;
            }
            else if (Config.CertificatePath != "")
            {
                X509Certificate cert = new X509Certificate(Config.CertificatePath, Config.CertificatePassword);
                Config.Certificate = cert;
                Log.Info("Loaded default certificate for: " + cert.Subject);
            }
            return base.Validate();
        }

        private readonly object _counterLock = new object();

        protected override void ServerStartThread()
        {
            Log.Info("Starting QUIC Server...");
            if (Config.Certificate == null)
            {
                throw new InvalidOperationException("QUIC Requires a certificate.");
            }
            ServerAuthenticationOptions = new SslServerAuthenticationOptions
            {
                ApplicationProtocols = [new SslApplicationProtocol(ProtocolConfiguration.Protocol)],
                ServerCertificate = Config.Certificate,
                RemoteCertificateValidationCallback = (sender, cert, chain, errors) =>
                {
                    return true;
                },
                ServerCertificateSelectionCallback = (sender, host) =>
                {
                    if (Config.Certificate == null)
                    {
                        Log.Error("Certificate null!");
                    }
                    return Config.Certificate;
                },
                ClientCertificateRequired = false,
            };
            ConnectionOptions = new QuicServerConnectionOptions()
            {
                DefaultCloseErrorCode = QuicNetworkClient.DefaultErrorCode,
                DefaultStreamErrorCode = QuicNetworkClient.DefaultStreamClosedCode,
                ServerAuthenticationOptions = this.ServerAuthenticationOptions
            };
            Task.Run(async () =>
            {
#pragma warning disable CS1998 // Async method lacks 'await' operators and will run synchronously
                _listener = await QuicListener.ListenAsync(new QuicListenerOptions()
                {
                    ListenEndPoint = IPEndPoint.Parse($"{Config.BindIP}:{Config.Port}"),
                    ApplicationProtocols = new List<System.Net.Security.SslApplicationProtocol>() { new SslApplicationProtocol(ProtocolConfiguration.Protocol) },
                    ConnectionOptionsCallback = async (con, info, token) =>
                    {
                        return ConnectionOptions;
                    }
                });
#pragma warning restore CS1998 // Async method lacks 'await' operators and will run synchronously
                Log.Info($"Started listening on {_listener.LocalEndPoint.Address}:{_listener.LocalEndPoint.Port}");
                int counter = 0;
                while (!_isShuttingDown)
                {
                    try
                    {
                        if (!ShouldAcceptConnections)
                        {
                            continue;
                        }
                        QuicConnection connection = await _listener.AcceptConnectionAsync();
                        if (!ShouldAcceptConnections)
                        {
                            await connection.CloseAsync(QuicNetworkClient.DefaultErrorCode);
                            continue;
                        }
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                QuicStream stream = await connection.AcceptInboundStreamAsync();
                                InitialConnectionDatagram datagram = new InitialConnectionDatagram();
                                byte[] buff = new byte[datagram.GetLength()];
                                await stream.ReadAsync(buff.AsMemory(0, datagram.GetLength()));
                                ByteReader reader = datagram.Deserialize(buff);
                                QuicTransport transport = new QuicTransport()
                                {
                                    Connection = connection,
                                    Stream = stream
                                };
                                switch (datagram.ConnectionMode)
                                {
                                    case InitialConnectionDatagram.Mode.Client:
                                        QuicNetworkClient client = (QuicNetworkClient)Activator.CreateInstance(ClientType);
                                        lock (_counterLock)
                                        {
                                            counter++;
                                            Log.Info($"Connecting client {counter} from {connection.RemoteEndPoint.Address}:{connection.RemoteEndPoint.Port}");
                                            client.InitRemoteClient(counter, transport);
                                        }
                                        await OnClientConnected(client);
                                        break;
                                    case InitialConnectionDatagram.Mode.Channel:
                                        ChannelIdentity identity = new ChannelIdentity();
                                        byte[] channelIdent = new byte[identity.GetLength()];
                                        await stream.ReadAsync(channelIdent.AsMemory(0, identity.GetLength()));
                                        identity.Deserialize(channelIdent);
                                        await OnChannelConnected(transport, datagram, identity);
                                        break;
                                }
                            }
                            catch (Exception ex)
                            {
                                Log.Error("Failed accepting client. Error: " + ex.ToString());
                            }
                        });
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex.ToString());
                    }
                }
            }).Wait();
        }
    }
}
#endif