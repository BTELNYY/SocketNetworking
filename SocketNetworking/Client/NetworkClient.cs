using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using SocketNetworking.Misc;
using SocketNetworking.Server;
using SocketNetworking.Shared;
using SocketNetworking.Shared.Attributes;
using SocketNetworking.Shared.Authentication;
using SocketNetworking.Shared.Events;
using SocketNetworking.Shared.Messages;
using SocketNetworking.Shared.NetworkObjects;
using SocketNetworking.Shared.PacketSystem;
using SocketNetworking.Shared.PacketSystem.Packets;
using SocketNetworking.Shared.Serialization;
using SocketNetworking.Shared.Streams;
using SocketNetworking.Shared.Transports;

namespace SocketNetworking.Client
{
    /// <summary>
    /// The <see cref="NetworkClient"/> class is the base class for all networking.
    /// </summary>
    public class NetworkClient
    {
        private static NetworkClient _instance;

        /// <summary>
        /// Gets the local singleton for the <see cref="NetworkClient"/>. Can only be called on the client, multiple <see cref="NetworkClient"/>s on the local context are not recommended. Technically, you can have as many as you'd like. But you would be restricted only having <see cref="NetworkInvokeOnClient"/>, as <see cref="INetworkObject"/>s would collide.
        /// </summary>
        public static NetworkClient LocalClient
        {
            get
            {
                if (NetworkManager.WhereAmI == ClientLocation.Remote)
                {
                    throw new InvalidOperationException("Cannot get local client from the server.");
                }
                return _instance;
            }
        }

        /// <summary>
        /// Initializes the NetworkClient, sets up logging, the <see cref="NetworkEncryption"/> manager as as well as the <see cref="NetworkStreams"/> support.
        /// </summary>
        protected NetworkClient() : base()
        {
            Log = new Log()
            {
                Prefix = $"[Client (No ID)]"
            };
            ClientCreated?.Invoke(this);
            _networkEncryptionManager = new NetworkEncryption(this);
            _streams = new NetworkStreams(this);
            PrivateInit();
            Init();
        }

        /// <summary>
        /// Forcefully remove client on destruction
        /// </summary>
        ~NetworkClient()
        {
            ClientDestroyed?.Invoke(ClientID);
            if (Clients.Contains(this))
            {
                Clients.Remove(this);
            }
            _instance = null;
        }

        #region Per Client (Non-Static) Events

        /// <summary>
        /// Called when the <see cref="INetworkAvatar"/> has changed.
        /// </summary>
        public event Action<INetworkAvatar> AvatarChanged;

        /// <summary>
        /// Called when the latency has changed.
        /// </summary>
        public event Action<long> LatencyChanged;

        protected void InvokeLatencyChanged(long value)
        {
            LatencyChanged?.Invoke(value);
        }

        /// <summary>
        /// Called when <see cref="Authenticated"/> changes states.
        /// </summary>
        public event Action AuthenticationStateChanged;

        /// <summary>
        /// Called on both Remote and Local clients when the connection has succeeded and the Socket is ready to use.
        /// </summary>
        public event Action ClientConnected;

        /// <summary>
        /// Called on the both Remote and Local clients when the connection stops. Note that Remote Clients will be destroyed.
        /// </summary>
        public event Action ClientDisconnected;

        /// <summary>
        /// Called when the <see cref="StopClient"/> finishes executing.
        /// </summary>
        public event Action ClientStopped;

        /// <summary>
        /// Called on both Remote and Local Clients when the connection state changes.
        /// </summary>
        public event Action<ConnectionState> ConnectionStateUpdated;

        /// <summary>
        /// Called on server and clients when an error is raised.
        /// </summary>
        public event Action<NetworkErrorData> ConnectionError;

        protected void InvokeConnectionError(NetworkErrorData data)
        {
            ConnectionError?.Invoke(data);
        }


        /// <summary>
        /// Called when the state of the <see cref="NetworkClient.Ready"/> variable changes. First variable is the old state, and the second is the new state. This event is fired on both Local and Remote clients.
        /// </summary>
        public event Action<bool, bool> ReadyStateChanged;

        /// <summary>
        /// Called on Local and Remote clients when a full packet is read.
        /// </summary>
        public event Action<PacketHeader, byte[]> PacketRead;

        protected void InvokePacketRead(PacketHeader header, byte[] data)
        {
            PacketRead?.Invoke(header, data);
        }

        /// <summary>
        /// Called when a packet is ready to handle, this event is never called if <see cref="NetworkClient.ManualPacketHandle"/> is set to false
        /// </summary>
        public event Action<PacketHeader, byte[]> PacketReadyToHandle;

        protected void InvokePacketReadyToHandle(PacketHeader header, byte[] data)
        {
            PacketReadyToHandle?.Invoke(header, data);
        }

        /// <summary>
        /// Called when a packet is ready to send, this event is never called if <see cref="NetworkClient.ManualPacketSend"/> is set to false.
        /// </summary>
        public event Action<Packet> PacketReadyToSend;

        /// <summary>
        /// Called when the Client ID is changed on the server or client, note that it is only invoked on the server when the <see cref="ServerDataPacket"/> has already been sent, meaning the client should be aware of its own <see cref="ClientID"/>, assuming packets arrive in order.
        /// </summary>
        public event Action ClientIdUpdated;

        protected void InvokeClientIdUpdated()
        {
            ClientIdUpdated?.Invoke();
        }

        /// <summary>
        /// Called when the <see cref="EncryptionState"/> has been set to <see cref="EncryptionState.SymmetricalReady"/> or higher.
        /// </summary>
        public event Action EncryptionComplete;

        /// <summary>
        /// Called when a <see cref="Packet"/> is about to be sent. if <see cref="ChoiceEvent.Accepted"/> is false, this is cancelled. See <see cref="ChoiceEvent.Accept"/> and <see cref="ChoiceEvent.Reject"/>
        /// </summary>
        public event EventHandler<PacketSendRequest> PacketSendRequest;

        protected bool InvokePacketSendRequest(Packet packet)
        {
            PacketSendRequest req = new PacketSendRequest(packet);
            PacketSendRequest?.Invoke(this, req);
            return req.Accepted;
        }

        /// <summary>
        /// Called when a <see cref="Packet"/> has been sent.
        /// </summary>
        public event Action<Packet> PacketSent;

        protected void InvokePacketSent(Packet packet)
        {
            PacketSent?.Invoke(packet);
        }

        protected virtual void LocalAddHeaders(ClientDataPacket packet)
        {

        }

        protected virtual void RemoteAddHeaders(ServerDataPacket packet)
        {

        }

        #endregion

        #region Static Events

        /// <summary>
        /// Called when any clients <see cref="Ready"/> state changes
        /// </summary>
        public static event Action<NetworkClient> ClientReadyStateChanged;

        /// <summary>
        /// Called when any clients <see cref="CurrentConnectionState"/> is changed
        /// </summary>
        public static event Action<NetworkClient> ClientConnectionStateChanged;

        /// <summary>
        /// Called when a network client is destroyed, gives the clients ID.
        /// </summary>
        public static event Action<int> ClientDestroyed;

        /// <summary>
        /// Called when <see cref="StopClient"/> finishes.
        /// </summary>
        public static event Action<NetworkClient> ClientStoppedStatic;

        /// <summary>
        /// Called when a client is created, gives the <see cref="NetworkClient"/> that was created.
        /// </summary>
        public static event Action<NetworkClient> ClientCreated;

        #endregion

        #region Properties


        /// <summary>
        /// Represents the stream to which all send packets will be written to.
        /// </summary>
        public Stream PacketOutMirror { get; set; }

        /// <summary>
        /// Represents the stream to which all received packets will be written to.
        /// </summary>
        public Stream PacketInMirror { get; set; }

        /// <summary>
        /// Represents the amount of <see cref="byte"/>s sent by the current <see cref="NetworkClient"/>.
        /// </summary>
        public virtual ulong BytesSent => Transport.SentBytes;

        /// <summary>
        /// Represents the amount of <see cref="byte"/>s received by the current <see cref="NetworkClient"/>.
        /// </summary>
        public virtual ulong BytesReceived => Transport.ReceivedBytes;

        /// <summary>
        /// Amount of times a packet will be attempted to be deserialized.
        /// </summary>
        public uint MaxPacketDeserializationRetries { get; set; } = 3;

        /// <summary>
        /// When true, the defined <see cref="INetworkAvatar"/> will be given to the user.
        /// </summary>
        public bool AutoAssignAvatar { get; set; } = true;

        /// <summary>
        /// When true, the library will call <see cref="ServerSyncNetworkObjects"/> automatically.
        /// </summary>
        public bool AutoSync { get; set; } = true;

        /// <summary>
        /// Maximum amount of milliseconds before a <see cref="KeepAlivePacket"/> is sent. By default, a <see cref="KeepAlivePacket"/> is sent every 5000ms, this is the standard for ping measurements.
        /// </summary>
        public double MaxMSBeforeKeepAlive { get; set; } = 5000;

        /// <summary>
        /// The calculated latency. Use <see cref="CheckLatency"/> to forcibly update this. You should see <see cref="MaxMSBeforeKeepAlive"/>.
        /// </summary>
        public long Latency => _latency;

        /// <summary>
        /// Provides the <see cref="SocketNetworking.Log"/> instance for this client. The <see cref="Log.Prefix"/> is set to contain the client ID for logging purposes.
        /// </summary>
        public Log Log { get; }

        INetworkAvatar _avatar;

        /// <summary>
        /// The Avatar of the <see cref="NetworkClient"/>. This can be specified in 
        /// </summary>
        public INetworkAvatar Avatar
        {
            get => _avatar;
            private set
            {
                _avatar = value;
                AvatarChanged?.Invoke(value);
            }
        }

        /// <summary>
        /// Only has instances on the local client. Use <see cref="NetworkServer.ConnectedClients"/> for server side clients.
        /// </summary>
        public static readonly HashSet<NetworkClient> Clients = new HashSet<NetworkClient>();


        protected int _clientId = 0;

        /// <summary>
        /// The clients Network Synced ID
        /// </summary>
        public int ClientID
        {
            get
            {
                return _clientId;
            }
        }

        private NetworkTransport _transport;

        /// <summary>
        /// The <see cref="NetworkTransport"/> that is being used primarily.
        /// </summary>
        public virtual NetworkTransport Transport
        {
            get
            {
                return _transport;
            }
            set
            {
                _transport = value;
            }
        }

        protected NetworkEncryption _networkEncryptionManager;

        /// <summary>
        /// The <see cref="NetworkEncryption"/> class handles public and private keygen, as well as decrypting and encrypting packets.
        /// </summary>
        public NetworkEncryption EncryptionManager
        {
            get
            {
                return _networkEncryptionManager;
            }
        }

        protected NetworkStreams _streams;

        /// <summary>
        /// The <see cref="NetworkStreams"/> class handles <see cref="NetworkSyncedStream"/>s and their subclasses.
        /// </summary>
        public NetworkStreams Streams
        {
            get
            {
                return _streams;
            }
        }

        protected AuthenticationProvider _provider;

        /// <summary>
        /// The <see cref="SocketNetworking.Shared.Authentication.AuthenticationProvider"/> Handles authentication between the server and client. It is useful for passwords, characters, tokens, etc. See <see cref="Authenticated"/>.
        /// </summary>
        public AuthenticationProvider AuthenticationProvider
        {
            get
            {
                return _provider;
            }
            set
            {
                _provider = value;
            }
        }

        /// <summary>
        /// Returns the Address to which the socket is connected too, In the format IP:Port
        /// </summary>
        public virtual string ConnectedIPAndPort
        {
            get
            {
                IPEndPoint remoteIpEndPoint = ConnectedPeer;
                return $"{remoteIpEndPoint.Address}:{remoteIpEndPoint.Port}";
            }
        }

        /// <summary>
        /// Returns the connection IP
        /// </summary>
        public virtual string ConnectedHostname
        {
            get
            {
                IPEndPoint remoteIpEndPoint = ConnectedPeer;
                return $"{remoteIpEndPoint.Address}";
            }
        }

        /// <summary>
        /// Returns the connection port
        /// </summary>
        public virtual int ConnectedPort
        {
            get
            {
                IPEndPoint remoteIpEndPoint = ConnectedPeer;
                return remoteIpEndPoint.Port;
            }
        }

        public virtual IPEndPoint ConnectedPeer
        {
            get
            {
                return Transport.Peer;
            }
        }

        private bool _authenticated = false;

        /// <summary>
        /// Determines if the <see cref="NetworkClient"/> has proved itself based on the <see cref="AuthenticationProvider"/>. This property can be set to any value at any time, and is synced accordingly. (Server -> Client)
        /// </summary>
        public bool Authenticated
        {
            get
            {
                return _authenticated;
            }
            set
            {
                if (CurrentClientLocation == ClientLocation.Local)
                {
                    throw new InvalidOperationException("Can't change authentication state on the client!");
                }
                _authenticated = value;
                AuthenticationStateUpdate authenticationStateUpdate = new AuthenticationStateUpdate
                {
                    State = value
                };
                Send(authenticationStateUpdate);
                AuthenticationStateChanged?.Invoke();
            }
        }

        private bool _ready = false;

        /// <summary>
        /// Determines the ready state of the <see cref="NetworkClient"/>, this has no effect on library logic but can be useful for applications using the library. Wrong. it has an effect. <see cref="NetworkServerConfig.AutoSync"/> is checked when the <see cref="Ready"/> state is updated to true. This value can be updated without extra networking logic as it is updated for you.
        /// </summary>
        public bool Ready
        {
            get
            {
                if (!IsConnected)
                {
                    return false;
                }
                return _ready;
            }
            set
            {
                if (!IsTransportConnected || CurrentConnectionState != ConnectionState.Connected)
                {
                    Log.Warning("Can't change ready state because the socket is not connected or the handshake isn't done.");
                    return;
                }
                ReadyStateUpdatePacket readyStateUpdatePacket = new ReadyStateUpdatePacket
                {
                    Ready = value
                };
                Send(readyStateUpdatePacket);
                if (CurrentClientLocation == ClientLocation.Remote)
                {
                    _ready = value;
                    ReadyStateChanged?.Invoke(!_ready, _ready);
                    ClientReadyStateChanged?.Invoke(this);
                    NetworkManager.SendReadyPulse(this, Ready);
                }
                if (value)
                {
                    Log.Success("Client Ready.");
                }
            }
        }


        private bool _manualPacketHandle = false;

        private bool _manualPacketSend = false;

        /// <summary>
        /// If true, the library will not handle packets automatically instead queueing them, you must call <see cref="NetworkClient.HandleNextPacket"/> to handle the next packet.
        /// </summary>
        public bool ManualPacketHandle
        {
            get => _manualPacketHandle;
            set
            {
                if (CurrentConnectionState == ConnectionState.Handshake)
                {
                    Log.Warning("Changing Packet read mode while the handshake has not yet finished, this may cause issues!");
                }
                _manualPacketHandle = value;
            }
        }

        /// <summary>
        /// Prevents the library from automatically sending packets, instead waiting for a call to <see cref="NetworkClient.SendNextPacket()"/>
        /// </summary>
        public bool ManualPacketSend
        {
            get => _manualPacketSend;
            set
            {
                if (CurrentConnectionState == ConnectionState.Handshake)
                {
                    Log.Warning("Changing Packet write mode while in handshake, things may break!");
                }
                _manualPacketSend = value;
            }
        }

        /// <summary>
        /// <see cref="bool"/> which determines if the client has connected to a server
        /// </summary>
        public virtual bool IsTransportConnected
        {
            get
            {
                if (Transport == null)
                {
                    return false;
                }
                if (CurrentClientLocation == ClientLocation.Remote && Transport.IsConnected)
                {
                    return true;
                }
                return Transport != null && Transport.IsConnected;
            }
        }

        /// <summary>
        /// Determines if the client is connected to anything.
        /// </summary>
        public virtual bool IsConnected
        {
            get
            {
                return (CurrentConnectionState == ConnectionState.Connected || CurrentConnectionState == ConnectionState.Handshake) && Transport.IsConnected;
            }
            set
            {
                if (!value)
                {
                    Disconnect();
                }
            }
        }

        /// <summary>
        /// <see cref="bool"/> which represents if the Client has been started
        /// </summary>
        private bool ClientStarted => CurrentClientLocation == ClientLocation.Remote || _clientActive;

        private ConnectionState _connectionState = ConnectionState.Disconnected;

        /// <summary>
        /// The <see cref="ConnectionState"/> of the current client. Can only be set by clients which have the <see cref="ClientLocation.Remote"/> <see cref="CurrentClientLocation"/>
        /// </summary>
        public ConnectionState CurrentConnectionState
        {
            get => _connectionState;
            set
            {
                if (CurrentClientLocation != ClientLocation.Remote)
                {
                    Log.Error("Local client tried changing state of connection, only servers can do so.");
                    return;
                }
                ConnectionUpdatePacket updatePacket = new ConnectionUpdatePacket
                {
                    State = value,
                    Reason = "Setter in remote."
                };
                Log.Info("Updating Connection State to: " + value);
                _connectionState = value;
                SendImmediate(updatePacket);
                //Log.Debug("con upd sent.");
                //Log.Debug("invoke con status updated");
                ConnectionStateUpdated?.Invoke(value);
                //Log.Debug("client con status updated invoked");
                ClientConnectionStateChanged?.Invoke(this);
                //Log.Debug("send update pulse!");
                NetworkManager.SendConnectedPulse(this);
                if (value == ConnectionState.Connected)
                {
                    Log.Success("Handshake Successful.");
                }
                //Log.Debug("Updated connection state.");
            }
        }

        private EncryptionState _encryptionState = EncryptionState.Disabled;

        /// <summary>
        /// Determines the <see cref="Shared.EncryptionState"/> of the current client.
        /// </summary>
        public EncryptionState EncryptionState
        {
            get
            {
                return _encryptionState;
            }
            protected set
            {
                _encryptionState = value;
                //Log.Debug($"Encryption State Updated: {_encryptionState}, As Number: {(int)_encryptionState}");
                if (value >= EncryptionState.SymmetricalReady)
                {
                    EncryptionComplete?.Invoke();
                }
            }
        }

        private bool _clientActive = false;

        private Thread _packetSenderThread;

        /// <summary>
        /// The Clients <see cref="Thread"/> which handles sending all packets.
        /// </summary>
        public Thread PacketSenderThread
        {
            get
            {
                return _packetSenderThread;
            }
        }

        private Thread _packetReaderThread;

        /// <summary>
        /// The Clients <see cref="Thread"/> which handles reading all packets
        /// </summary>
        public Thread PacketReaderThread
        {
            get
            {
                return _packetReaderThread;
            }
        }

        private ClientLocation _clientLocation = ClientLocation.Local;

        /// <summary>
        /// The current location of the client. Remote = On the server, Local = On the local client
        /// </summary>
        public ClientLocation CurrentClientLocation
        {
            get
            {
                return _clientLocation;
            }
        }


        private ProtocolConfiguration _clientConfiguration = new ProtocolConfiguration();

        /// <summary>
        /// Represents expected protocol and version from server. Note that the set statement will fail is the client is connected to a server.
        /// </summary>
        public ProtocolConfiguration ClientConfiguration
        {
            get
            {
                return _clientConfiguration;
            }
            set
            {
                if (IsTransportConnected)
                {
                    Log.Error("Can't update NetworkConfiguration while client is connected.");
                    return;
                }
                _clientConfiguration = value;
            }
        }


        protected bool _shuttingDown = false;

        /// <summary>
        /// This boolean is set to true when the <see cref="StopClient"/> function is called. It is intended to be a kill switch for the client.
        /// </summary>
        public bool ShuttingDown => _shuttingDown;

        /// <summary>
        /// Returns the amount of <see cref="Packet"/>s left to read, this is always zero if <see cref="NetworkClient.ManualPacketHandle"/> is false
        /// </summary>
        public int PacketsLeftToRead
        {
            get
            {
                return _toReadPackets.Reader.Count;
            }
        }

        /// <summary>
        /// Returns the amount of Packets left to send.
        /// </summary>
        public int PacketsLeftToSend
        {
            get
            {
                return _toSendPackets.Reader.Count;
            }
        }

        private bool _noPacketHandling = false;

        /// <summary>
        /// When true, no <see cref="Packet"/>s can be sent or Received by the <see cref="NetworkClient"/>. This is usually used with the <see cref="SupportsSSL"/> property to ensure proper SSL communication.
        /// </summary>
        public bool NoPacketHandling
        {
            get
            {
                return _noPacketHandling;
            }
            set
            {
                _noPacketHandling = value;
            }
        }

        private bool _noPacketSending = false;

        /// <summary>
        /// Prevents the current <see cref="NetworkClient"/> from sending any <see cref="Packet"/>s, Except with <see cref="SendImmediate(Packet)"/>.
        /// </summary>
        public bool NoPacketSending
        {
            get
            {
                return _noPacketSending;
            }
            set
            {
                _noPacketSending = value;
            }
        }

        #endregion

        #region Encryption

        /// <summary>
        /// Requests encryption from the remote server.
        /// </summary>
        /// <returns>
        /// <see langword="false"/> if the remote server has its encryption state as <see cref="ServerEncryptionMode.Disabled"/>, true otherwise.
        /// </returns>
        public bool ClientRequestEncryption()
        {
            return NetworkInvokeBlockingOnClient<bool>((Func<NetworkHandle, bool>)ServerGetEncryptionRequest);
        }

        [NetworkInvokable(NetworkDirection.Client)]
        private bool ServerGetEncryptionRequest(NetworkHandle handle)
        {
            if (NetworkServer.Config.EncryptionMode == ServerEncryptionMode.Disabled)
            {
                return false;
            }
            if (NetworkServer.Config.EncryptionMode == ServerEncryptionMode.Required)
            {
                return true;
            }
            ServerBeginEncryption();
            return true;
        }

        /// <summary>
        /// Forces the server to begin encryption with the local client. If the client fails to handshake in time, they will be disconnected. Calling this method on the local client or with encryption active does nothing.
        /// </summary>
        public void ServerBeginEncryption()
        {
            if (CurrentClientLocation != ClientLocation.Remote || EncryptionState > EncryptionState.Disabled)
            {
                return;
            }
            EncryptionPacket packet = new EncryptionPacket
            {
                EncryptionFunction = EncryptionFunction.AsymmetricalKeySend,
                PublicKey = EncryptionManager.MyPublicKey
            };
            _encryptionState = EncryptionState.Handshake;
            Send(packet);
            CallbackTimer<NetworkClient> timer = new CallbackTimer<NetworkClient>((x) =>
            {
                int encryptionState = (int)x.EncryptionState;
                if (encryptionState < 2)
                {
                    x.Disconnect("Failed Encryption Handshake.");
                }
            }, this, 10f);
            timer.Start();
        }

        #endregion

        #region Init

        /// <summary>
        /// Called on the server and client when a client is created.
        /// </summary>
        public virtual void Init()
        {

        }


        /// <summary>
        /// Called on both server and client before <see cref="Init"/>
        /// </summary>
        protected virtual void PrivateInit()
        {

        }

        /// <summary>
        /// Used when initializing a <see cref="NetworkClient"/> object on the server. Do not call this on the local client.
        /// </summary>
        /// <param name="clientId">
        /// Given ClientID
        /// </param>
        /// <param name="transport">
        /// The <see cref="NetworkTransport"/> object which handles data transport.
        /// </param>
        public virtual void InitRemoteClient(int clientId, NetworkTransport transport)
        {
            _clientId = clientId;
            Log.Prefix = $"[Client {clientId}]";
            Transport = transport;
            transport.Client = this;
            _clientLocation = ClientLocation.Remote;
            if (NetworkServer.Authenticator != null)
            {
                AuthenticationProvider = (AuthenticationProvider)Activator.CreateInstance(NetworkServer.Authenticator);
            }
            ClientConnected += OnRemoteClientConnected;
            ClientConnected?.Invoke();
            ReadyStateChanged += OnReadyStateChanged;
        }

        /// <summary>
        /// Should be called locally to initialize the client, switching it from just being created to being ready to be used.
        /// </summary>
        public virtual void InitLocalClient()
        {
            if (_instance != null && _instance != this)
            {
                throw new InvalidOperationException("Having several active clients is not allowed.");
            }
            _instance = this;
            if (Transport != null)
            {
                Transport.Client = this;
            }
            _clientLocation = ClientLocation.Local;
            ClientConnected += OnLocalClientConnected;
        }

        #endregion

        #region Connection Management

        /// <summary>
        /// Attempts to connect an IP and port. Note that if this operation fails, nothing is started, meaning you can call this method again without extra cleanup. Calling this method however, instantly drops the current socket. Do NOT call this if your client is already connected. Can only be run on the Local client.
        /// </summary>
        /// <param name="hostname">
        /// A <see cref="string"/> of the hostname.
        /// </param>
        /// <param name="port">
        /// An <see cref="ushort"/> representation of the port
        /// </param>
        /// <returns>
        /// A <see cref="bool"/> indicating connection success. Note this only returns the status of the socket connection, not of the full connection action. E.g. you can still fail to connect if the server refuses to accept the client.
        /// </returns>
        public virtual bool Connect(string hostname, ushort port)
        {
            if (CurrentClientLocation == ClientLocation.Remote)
            {
                Log.Error("Cannot connect to other servers from remote.");
                return false;
            }
            if (IsTransportConnected)
            {
                Log.Error("Can't connect: Already connected to a server.");
                return false;
            }
            string finalHostname;
            if (!IPAddress.TryParse(hostname, out IPAddress ip))
            {
                try
                {
                    IPHostEntry entry = Dns.GetHostEntry(hostname);
                    if (entry.AddressList.Length == 0)
                    {
                        Log.Error($"Can't find host {hostname}");
                        return false;
                    }
                    else
                    {
                        finalHostname = entry.AddressList[0].ToString();
                    }
                    if (hostname == "localhost")
                    {
                        finalHostname = "localhost";
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("DNS Resolution failed. " + ex.ToString());
                    return false;
                }
            }
            else
            {
                finalHostname = hostname;
            }
            Log.Info($"Connecting to {finalHostname}:{port}...");
            try
            {
                Exception ex = Transport.Connect(finalHostname, port);
                if (ex != null)
                {
                    throw ex;
                }
                InitialConnectionDatagram datagram = new InitialConnectionDatagram()
                {
                    ConnectionMode = InitialConnectionDatagram.Mode.Client,
                    ClientId = 0
                };
                Transport.Send(datagram.Serialize().Data);
            }
            catch (Exception ex)
            {
                NetworkErrorData networkErrorData = new NetworkErrorData("Connection Failed: " + ex.ToString(), false);
                ConnectionError?.Invoke(networkErrorData);
                Log.Error($"Failed to connect: \n {ex}");
                return false;
            }
            StartClient();
            return true;
        }

        public virtual async Task<bool> ConnectAsync(string hostname, ushort port)
        {
            if (CurrentClientLocation == ClientLocation.Remote)
            {
                Log.Error("Cannot connect to other servers from remote.");
                return false;
            }
            if (IsTransportConnected)
            {
                Log.Error("Can't connect: Already connected to a server.");
                return false;
            }
            string finalHostname;
            if (!IPAddress.TryParse(hostname, out IPAddress ip))
            {
                try
                {
                    IPHostEntry entry = Dns.GetHostEntry(hostname);
                    if (entry.AddressList.Length == 0)
                    {
                        Log.Error($"Can't find host {hostname}");
                        return false;
                    }
                    else
                    {
                        finalHostname = entry.AddressList[0].ToString();
                    }
                    if (hostname == "localhost")
                    {
                        finalHostname = "localhost";
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("DNS Resolution failed. " + ex.ToString());
                    return false;
                }
            }
            else
            {
                finalHostname = hostname;
            }
            Log.Info($"Connecting to {finalHostname}:{port}...");
            try
            {
                Exception ex = await Transport.ConnectAsync(finalHostname, port);
                if (ex != null)
                {
                    throw ex;
                }
            }
            catch (Exception ex)
            {
                NetworkErrorData networkErrorData = new NetworkErrorData("Connection Failed: " + ex.ToString(), false);
                ConnectionError?.Invoke(networkErrorData);
                Log.Error($"Failed to connect: \n {ex}");
                return false;
            }
            StartClient();
            return true;
        }

        public virtual async Task DisconnectAsync(string message)
        {
            ConnectionUpdatePacket connectionUpdatePacket = new ConnectionUpdatePacket
            {
                State = ConnectionState.Disconnected,
                Reason = message
            };
            await SendImmediateAsync(connectionUpdatePacket);
            _connectionState = ConnectionState.Disconnected;
            NetworkErrorData errorData = new NetworkErrorData("Disconnected. Reason: " + connectionUpdatePacket.Reason, false);
            ConnectionError?.Invoke(errorData);
            ClientDisconnected?.Invoke();
            if (CurrentClientLocation == ClientLocation.Remote)
            {
                Log.Info($"Disconnecting Client {ClientID} for " + message);
            }
            if (CurrentClientLocation == ClientLocation.Local)
            {
                Log.Info("Disconnecting from server. Reason: " + message);
            }
            StopClient();
        }

        public virtual async Task DisconnectAsync()
        {
            await DisconnectAsync("Disconnected");
        }

        /// <summary>
        /// Send a disconnect message to the other party and kill local client
        /// </summary>
        /// <param name="message">
        /// A <see cref="string"/> which to send as a message to the other party.
        /// </param>
        public virtual void Disconnect(string message)
        {
            ConnectionUpdatePacket connectionUpdatePacket = new ConnectionUpdatePacket
            {
                State = ConnectionState.Disconnected,
                Reason = message
            };
            SendImmediate(connectionUpdatePacket);
            _connectionState = ConnectionState.Disconnected;
            NetworkErrorData errorData = new NetworkErrorData("Disconnected. Reason: " + connectionUpdatePacket.Reason, false);
            ConnectionError?.Invoke(errorData);
            ClientDisconnected?.Invoke();
            if (CurrentClientLocation == ClientLocation.Remote)
            {
                Log.Info($"Disconnecting Client {ClientID} for " + message);
            }
            if (CurrentClientLocation == ClientLocation.Local)
            {
                Log.Info("Disconnecting from server. Reason: " + message);
            }
            StopClient();
        }

        /// <summary>
        /// Disconnects the connection with the reason "Disconnected"
        /// </summary>
        public void Disconnect()
        {
            Disconnect("Disconnected");
        }

        /// <summary>
        /// Stops the client, removing the Thread and closing the socket
        /// </summary>
        public virtual void StopClient()
        {
            if (_shuttingDown)
            {
                return;
            }
            Log.Info("Closing Client!");
            _shuttingDown = true;
            NoPacketHandling = true;
            _connectionState = ConnectionState.Disconnected;
            Transport?.Close();
            if (CurrentClientLocation == ClientLocation.Remote)
            {
                OnRemoteStopClient();
            }
            else
            {
                OnLocalStopClient();
            }
            _toReadPackets = null;
            _toSendPackets = null;
            if (Clients.Contains(this))
            {
                Clients.Remove(this);
            }
            ClientStopped?.Invoke();
            ClientStoppedStatic?.Invoke(this);
            GC.Collect();
        }

        /// <summary>
        /// Called in <see cref="StopClient"/> when the client is stopping, and is a local client.
        /// </summary>
        protected virtual void OnLocalStopClient()
        {
            NetworkManager.SendDisconnectedPulse(this);
#if NET48
            _packetReaderThread?.Abort();
            _packetSenderThread?.Abort();
#endif
            _packetReaderThread = null;
            _packetSenderThread = null;
        }

        /// <summary>
        /// Called in <see cref="StopClient"/> when the client is stopping, and is a remote client.
        /// </summary>
        protected virtual void OnRemoteStopClient()
        {
            NetworkServer.RemoveClient(this);
        }

        /// <summary>
        /// Called internally to start the client. Does not connect to anything, just prepares the system to work.
        /// </summary>
        protected virtual void StartClient()
        {
            if (CurrentClientLocation == ClientLocation.Remote)
            {
                Log.Error("Can't start client on remote, started by constructor.");
                return;
            }
            if (ClientStarted)
            {
                Log.Error("Can't start client, already started.");
                return;
            }
            Log.Info("Starting client!");
#if NET48
            _packetReaderThread?.Abort();
            _packetSenderThread?.Abort();
#endif
            _packetReaderThread = new Thread(PacketReaderThreadMethod);
            _packetSenderThread = new Thread(PacketSenderThreadMethod);
            //Log.Debug("Threads Create Done");
            _clientActive = true;
            _shuttingDown = false;
            //Log.Debug("Threads Start");
            _packetReaderThread.Start();
            _packetSenderThread.Start();
            //Log.Debug("Threads Start Done");
            //Log.Debug("Create Queues");
            _toReadPackets = Channel.CreateUnbounded<ReadPacketInfo>();
            _toSendPackets = Channel.CreateUnbounded<Packet>();
            //Log.Debug("Done Create Queues");
            ClientConnected?.Invoke();
            Clients.Add(this);
            //Log.Debug("Client started");
        }

        #endregion

        #region Packet Mirroring

        /// <summary>
        /// Writes given <paramref name="bytes"/> to the <see cref="PacketOutMirror"/> stream (checks if the stream is open, writable, etc etc)
        /// </summary>
        /// <param name="bytes"></param>
        protected void MirrorSend(byte[] bytes)
        {
            if (PacketInMirror == null) return;
            if (!PacketInMirror.CanWrite)
            {
                Log.Error("Can't write to out packet mirror.");
                return;
            }
            PacketInMirror?.Write(bytes, 0, bytes.Length);
        }

        /// <summary>
        /// Writes given <paramref name="bytes"/> to the <see cref="PacketOutMirror"/> stream (checks if the stream is open, writable, etc etc)
        /// </summary>
        /// <param name="bytes"></param>
        protected async Task MirrorSendAsync(byte[] bytes)
        {
            if (PacketInMirror == null) return;
            if (!PacketInMirror.CanWrite)
            {
                Log.Error("Can't write to out packet mirror.");
                return;
            }
            await PacketInMirror?.WriteAsync(bytes, 0, bytes.Length);
        }

        /// <summary>
        /// Writes given <paramref name="bytes"/> to the <see cref="PacketInMirror"/> stream (checks if the stream is open, writable, etc etc)
        /// </summary>
        /// <param name="bytes"></param>
        protected void MirrorRead(byte[] bytes)
        {
            if (PacketOutMirror == null) return;
            if (!PacketOutMirror.CanWrite)
            {
                Log.Error("Can't write to in packet mirror.");
                return;
            }
            PacketOutMirror?.Write(bytes, 0, bytes.Length);
        }

        /// <summary>
        /// Writes given <paramref name="bytes"/> to the <see cref="PacketInMirror"/> stream (checks if the stream is open, writable, etc etc)
        /// </summary>
        /// <param name="bytes"></param>
        protected async Task MirrorReadAsync(byte[] bytes)
        {
            if (PacketOutMirror == null) return;
            if (!PacketOutMirror.CanWrite)
            {
                Log.Error("Can't write to in packet mirror.");
                return;
            }
            await PacketOutMirror?.WriteAsync(bytes, 0, bytes.Length);
        }

        #endregion

        #region Packet Sending

        /// <summary>
        /// Sends the next <see cref="Packet"/> from the send queue. If <see cref="ManualPacketSend"/> is false, this method does nothing.
        /// </summary>
        public void SendNextPacket()
        {
            if (!ManualPacketSend)
            {
                return;
            }
            SendNextPacketInternal();
        }

        /// <summary>
        /// Forces the library to send the provided packet immediately on the calling thread. This is not a good idea, and should not be used.
        /// </summary>
        /// <param name="packet"></param>
        public virtual void SendImmediate(Packet packet)
        {
            if (NoPacketHandling)
            {
                //Log.Debug("No packet handling!");
                return;
            }
            if (!Transport.IsConnected)
            {
                //Log.Debug("Transport not connected?");
                return;
            }
            PreparePacket(ref packet);
            byte[] fullBytes = SerializePacket(packet);
            try
            {
                //Log.Debug($"Send to {packet.Destination}");
                Exception ex = Transport.Send(fullBytes, packet.Destination);
                MirrorSend(fullBytes);
                if (ex != null)
                {
                    throw ex;
                }
                //Log.Debug("Sent!");
            }
            catch (Exception ex)
            {
                Log.Error("Failed to send packet immediate! Error:\n" + ex.ToString());
                NetworkErrorData networkErrorData = new NetworkErrorData("Failed to send packet: " + ex.ToString(), true);
                ConnectionError?.Invoke(networkErrorData);
            }
        }

        /// <summary>
        /// Sends the <paramref name="packet"/> immediately. Async
        /// </summary>
        /// <param name="packet"></param>
        /// <returns></returns>
        public virtual async Task SendImmediateAsync(Packet packet)
        {
            if (NoPacketHandling)
            {
                //Log.Debug("No packet handling!");
                return;
            }
            if (!Transport.IsConnected)
            {
                //Log.Debug("Transport not connected?");
                return;
            }
            PreparePacket(ref packet);
            byte[] fullBytes = SerializePacket(packet);
            try
            {
                //Log.Debug($"Send to {packet.Destination}");
                Exception ex = await Transport.SendAsync(fullBytes, packet.Destination);
                await MirrorSendAsync(fullBytes);
                if (ex != null)
                {
                    throw ex;
                }
                //Log.Debug("Sent!");
            }
            catch (Exception ex)
            {
                Log.Error("Failed to send packet immediate! Error:\n" + ex.ToString());
                NetworkErrorData networkErrorData = new NetworkErrorData("Failed to send packet: " + ex.ToString(), true);
                ConnectionError?.Invoke(networkErrorData);
            }
        }

        /// <summary>
        /// Queues a <see cref="Packet"/> to be sent through the <see cref="Transport"/>.
        /// If <see cref="IsTransportConnected"/> is false, this method will return early, not sending anything.
        /// </summary>
        /// <param name="packet"></param>
        public void Send(Packet packet)
        {
            if (!IsTransportConnected)
            {
                Log.Warning("Can't Send packet, not connected!");
                ConnectionError?.Invoke(new NetworkErrorData("Tried to send packets while not connected.", IsTransportConnected));
                return;
            }
            else
            {
                _toSendPackets.Writer.WriteAsync(packet).AsTask().Wait();
                if (ManualPacketSend)
                {
                    PacketReadyToSend?.Invoke(packet);
                }
            }
        }


        /// <summary>
        /// Sends a <see cref="Packet"/> as if directed from/to a <see cref="INetworkObject"/>. Internally calls <see cref="Send(Packet)"/>.
        /// </summary>
        /// <param name="packet"></param>
        /// <param name="sender"></param>
        public void Send(TargetedPacket packet, INetworkObject sender)
        {
            packet.NetworkIDTarget = sender.NetworkID;
            Send(packet);
        }

        /// <summary>
        /// Sends a <see cref="Packet"/> with the <see cref="PacketFlags.Priority"/> flag set to the <paramref name="priority"/> value. Internally calls <see cref="Send(Packet)"/>
        /// </summary>
        /// <param name="packet"></param>
        /// <param name="priority"></param>
        public void Send(Packet packet, bool priority)
        {
            packet.Flags = priority ? packet.Flags |= PacketFlags.Priority : packet.Flags &= ~PacketFlags.Priority;
            Send(packet);
        }

        /// <summary>
        /// Sends a <see cref="Packet"/> with the <see cref="PacketFlags.Priority"/> flag set to the <paramref name="priority"/> value, and the <see cref="Packet.NetowrkIDTarget"/> is set to the <see cref="INetworkObject.NetworkID"/> of the <paramref name="sender"/>. Internally calls <see cref="Send(Packet)"/>.
        /// </summary>
        /// <param name="packet"></param>
        /// <param name="sender"></param>
        /// <param name="priority"></param>
        public void Send(TargetedPacket packet, INetworkObject sender, bool priority)
        {
            packet.NetworkIDTarget = sender.NetworkID;
            packet.Flags = priority ? packet.Flags |= PacketFlags.Priority : packet.Flags &= ~PacketFlags.Priority;
            Send(packet);
        }

        #endregion

        #region Network Invoke

        /// <summary>
        /// Preforms a non-blocking Network Invocation (Like an RPC)
        /// </summary>
        /// <param name="target"></param>
        /// <param name="methodName"></param>
        /// <param name="args"></param>
        [Obsolete("Use the delegate overload instead of the method name by string.")]
        public void NetworkInvoke(object target, string methodName, params object[] args)
        {
            NetworkManager.NetworkInvoke(target, this, methodName, args);
        }

        /// <summary>
        /// Peforms an Rpc on the current client given the <paramref name="target"/> and <paramref name="args"/>. Return type is ignored.
        /// </summary>
        /// <param name="target"></param>
        /// <param name="args"></param>
        public void NetworkInvokeOnClient(Delegate target, params object[] args)
        {
            NetworkManager.NetworkInvoke(this, target, true, args);
        }

        /// <summary>
        /// Preforms a non-blocking Network Invocation (Like an RPC). This will try to find the method on the current <see cref="NetworkClient"/>
        /// </summary>
        /// <param name="methodName"></param>
        /// <param name="args"></param>
        [Obsolete("Prefer delegate overload over method name string.")]
        public void NetworkInvokeOnClient(string methodName, params object[] args)
        {
            NetworkManager.NetworkInvoke(this, this, methodName, args);
        }

        /// <summary>
        /// Preforms a blocking Network Invocation (Like an RPC) and attempts to return you a value. This will try to find the method on the current <see cref="NetworkClient"/>
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="methodName"></param>
        /// <param name="args"></param>
        /// <param name="maxTimeMs"></param>
        /// <returns></returns>
        [Obsolete("Prefer delegate method over method name string.")]
        public T NetworkInvokeBlockingOnClient<T>(string methodName, float maxTimeMs = 5000, params object[] args)
        {
            return NetworkManager.NetworkInvokeBlocking<T>(this, this, methodName, args, maxTimeMs);
        }

        /// <summary>
        /// Preforms a blocking Network Invocation (Like an RPC) and attempts to return you a value. This will try to find the method on the current <see cref="NetworkClient"/>
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="methodName"></param>
        /// <param name="args"></param>
        /// <param name="maxTimeMs"></param>
        /// <returns></returns>
        public T NetworkInvokeBlockingOnClient<T>(Delegate @delegate, float maxTimeMs = 5000, params object[] args)
        {
            return NetworkManager.NetworkInvokeBlocking<T>(this, @delegate, args, maxTimeMs);
        }

        /// <summary>
        /// Preforms a blocking Network Invocation (Like an RPC) and attempts to return you a value.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="methodName"></param>
        /// <param name="args"></param>
        /// <param name="maxTimeMs"></param>
        /// <returns></returns>
        [Obsolete("Prefer delegate over method name string.")]
        public T NetworkInvokeBlocking<T>(object obj, string methodName, float maxTimeMs = 5000, params object[] args)
        {
            return NetworkManager.NetworkInvokeBlocking<T>(obj, this, methodName, args, maxTimeMs);
        }

        /// <summary>
        /// Performs a blocking remote call.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="target"></param>
        /// <param name="maxTimeMs"></param>
        /// <param name="args"></param>
        /// <returns></returns>
        public T NetworkInvokeBlocking<T>(Delegate target, float maxTimeMs = 5000, params object[] args)
        {
            return NetworkManager.NetworkInvokeBlocking<T>(this, target, args, maxTimeMs);
        }

        /// <summary>
        /// Performs an async remote call.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="target"></param>
        /// <param name="token"></param>
        /// <param name="args"></param>
        /// <returns></returns>
        public Task<T> NetworkInvokeAsync<T>(Delegate target, CancellationToken token = default, params object[] args)
        {
            return NetworkManager.NetworkInvokeAsync<T>(this, target, token, args);
        }

        /// <summary>
        /// Preforms a non-blocking Network Invocation and returns a <see cref="NetworkInvocationCallback{T}"/> which contains a <see cref="NetworkInvocationCallback{T}.Callback"/> which you can listen to get the return value (if any). 
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="methodName"></param>
        /// <param name="args"></param>
        /// <returns></returns>
        [Obsolete("Prefer delegate overload over method name string.")]
        public NetworkInvocationCallback<T> NetworkInvokeBlockingCallback<T>(string methodName, params object[] args)
        {
            return NetworkManager.NetworkInvoke<T>(this, this, methodName, args);
        }

        public NetworkInvocationCallback<T> NetworkInvokeBlockingCallback<T>(Delegate @delegate, params object[] args)
        {
            return NetworkManager.NetworkInvoke<T>(this, @delegate, args);
        }

        #endregion

        #region Internal Events

        void OnLocalClientConnected()
        {
            if (CurrentClientLocation != ClientLocation.Local)
            {
                return;
            }
            ClientDataPacket dataPacket = new ClientDataPacket
            {
                Configuration = ClientConfiguration
            };
            LocalAddHeaders(dataPacket);
            //Log.Debug(dataPacket.ToString());
            Send(dataPacket);
        }

        void OnRemoteClientConnected()
        {
            if (CurrentClientLocation != ClientLocation.Remote)
            {
                Log.Error("OnRemoteClientConnected called on local client.");
                return;
            }
            CurrentConnectionState = ConnectionState.Handshake;
        }

        #endregion

        #region Sending/receiving

        #region Sending

        protected object streamLock = new object();

        protected Channel<Packet> _toSendPackets = Channel.CreateUnbounded<Packet>();

        /// <summary>
        /// Actually performs the sending of the next packet.
        /// </summary>
        protected virtual void SendNextPacketInternal()
        {
            if (NoPacketHandling)
            {
                return;
            }
            if (NoPacketSending)
            {
                return;
            }
            if (_toSendPackets.Reader.Count == 0)
            {
                return;
            }
            bool read = _toSendPackets.Reader.TryRead(out Packet packet);
            if (!read)
            {
                Log.Warning("Failed to TryRead packet from send queue. (Why are you not using the async API?)");
                return;
            }
            PreparePacket(ref packet);
            if (!InvokePacketSendRequest(packet))
            {
                return;
            }
            byte[] fullBytes = SerializePacket(packet);
            try
            {
                //Log.Debug($"Sending packet: {packet.ToString()}");
                //bytesSent += (ulong)fullBytes.Length;
                Exception ex = Transport.Send(fullBytes, packet.Destination);
                MirrorSend(fullBytes);
                if (ex != null)
                {
                    throw ex;
                }
                //Log.Debug("Packet sent!");
            }
            catch (Exception ex)
            {
                Log.Error("Failed to send packet! Error:\n" + ex.ToString());
                NetworkErrorData networkErrorData = new NetworkErrorData("Failed to send packet: " + ex.ToString(), true);
                ConnectionError?.Invoke(networkErrorData);
            }
            InvokePacketSent(packet);
        }

        protected virtual async Task SendNextPacketInternalAsync()
        {
            if (NoPacketHandling)
            {
                return;
            }
            if (NoPacketSending)
            {
                return;
            }
            Packet packet = await _toSendPackets.Reader.ReadAsync();
            PreparePacket(ref packet);
            if (!InvokePacketSendRequest(packet))
            {
                return;
            }
            byte[] fullBytes = SerializePacket(packet);
            try
            {
                //Log.Debug($"Sending packet: {packet.ToString()}");
                //bytesSent += (ulong)fullBytes.Length;
                Exception ex = await Transport.SendAsync(fullBytes, packet.Destination);
                await MirrorSendAsync(fullBytes);
                if (ex != null)
                {
                    throw ex;
                }
                //Log.Debug("Packet sent!");
            }
            catch (Exception ex)
            {
                Log.Error("Failed to send packet! Error:\n" + ex.ToString());
                NetworkErrorData networkErrorData = new NetworkErrorData("Failed to send packet: " + ex.ToString(), true);
                ConnectionError?.Invoke(networkErrorData);
            }
            InvokePacketSent(packet);
        }

        /// <summary>
        /// Called before serialization, if the base is not called, the <see cref="Packet.Source"/> will be null.
        /// </summary>
        /// <param name="packet"></param>
        protected virtual void PreparePacket(ref Packet packet)
        {
            if (packet == null)
            {
                Log.Error("Packet is null!");
                return;
            }
            if (Transport == null || Transport.LocalEndPoint == null || Transport.Peer == null)
            {
                Log.Error("Packet prep failed: Transport error.");
                return;
            }
            packet.Source = Transport.LocalEndPoint;
            packet.SendTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            //Port 0 is not a valid port.
            if (packet.Destination.Port == 0)
            {
                //Log.Warning("Port 0 is not a valid port fixing...");
                packet.Destination = Transport.Peer;
            }
            bool validationSuccess = packet.ValidatePacket();
            if (!validationSuccess)
            {
                Log.Error($"Invalid packet: {packet}");
            }
        }

        /// <summary>
        /// Serializes the packet. This method also applies Encryption as per <see cref="EncryptionState"/> and flags according to <see cref="Packet.Flags"/>
        /// </summary>
        /// <param name="packet"></param>
        /// <returns></returns>
        protected virtual byte[] SerializePacket(Packet packet)
        {
            int currentEncryptionState = (int)EncryptionState;
            if (currentEncryptionState >= (int)EncryptionState.SymmetricalReady && !packet.Flags.HasFlag(PacketFlags.NoAES))
            {
                //Log.Debug("Encrypting using SYMMETRICAL");
                packet.Flags |= PacketFlags.SymmetricalEncrypted;
            }
            else if (currentEncryptionState >= (int)EncryptionState.AsymmetricalReady && !packet.Flags.HasFlag(PacketFlags.NoRSA))
            {
                //Log.Debug("Encrypting using ASYMMETRICAL");
                //packet.Flags = packet.Flags.SetFlag(PacketFlags.AsymmetricalEncrypted, true);
            }
            else
            {
                //Ensure the packet isn't encrypted if we don't support it.
                //Log.Debug("Encryption is not supported at this moment, ensuring it isn't flagged as being enabled on this packet.");
                packet.Flags &= ~PacketFlags.AsymmetricalEncrypted;
                packet.Flags &= ~PacketFlags.SymmetricalEncrypted;
            }
            if (!packet.ValidateFlags())
            {
                Log.Error($"Packet send failed! {packet}");
                return null;
            }
            //Log.Debug("Active Flags: " + string.Join(", ", packet.Flags.GetActiveFlags()));
            byte[] packetBytes = packet.Serialize().Data;
            byte[] packetHeaderBytes = packetBytes.Take(PacketHeader.HeaderLength - sizeof(int)).ToArray();
            byte[] packetDataBytes = packetBytes.Skip(PacketHeader.HeaderLength - sizeof(int)).ToArray();
            //StringBuilder hex = new StringBuilder(packetBytes.Length * 2);
            //Log.Debug("Raw Serialized Packet: \n" + hex.ToString());
            if (packetDataBytes.Length > 1024 && !packet.Flags.HasFlag(PacketFlags.Compressed))
            {
                packet.Flags |= PacketFlags.Compressed;
                //Log.Warning($"Forcing compression, the packet is larger than one kb! ({packetDataBytes.Length})");
                return SerializePacket(packet);
            }
            if (packet.Flags.HasFlag(PacketFlags.Compressed))
            {
                //Log.Debug("Compressing the packet.");
                packetDataBytes = packetDataBytes.Compress();
                //Log.Debug("New Packet size (after compression): " + packetDataBytes.Length);
            }
            if (packet.Flags.HasFlag(PacketFlags.AsymmetricalEncrypted))
            {
                if (currentEncryptionState < (int)EncryptionState.AsymmetricalReady)
                {
                    //Log.Error("Encryption cannot be done at this point: Not ready.");
                    return null;
                }
                if (packetDataBytes.Length > NetworkEncryption.MaxBytesForAsymmetricalEncryption)
                {
                    Log.Warning($"Packet is too large for RSA! Packet Size: {packetDataBytes.Length}, Max Packet Size: {NetworkEncryption.MaxBytesForAsymmetricalEncryption}. Packet: {packet}");
                    packet.Flags |= PacketFlags.NoRSA;
                    return SerializePacket(packet);
                }
                else
                {
                    //Log.Debug("Encrypting Packet: Asymmetrical");
                    packetDataBytes = EncryptionManager.Encrypt(packetDataBytes, false);
                }
            }
            if (packet.Flags.HasFlag(PacketFlags.SymmetricalEncrypted))
            {
                if (currentEncryptionState < (int)EncryptionState.SymmetricalReady)
                {
                    Log.Error("Encryption cannot be done at this point: Not ready.");
                    return null;
                }
                //Log.Debug("Encrypting Packet: Symmetrical");
                packetDataBytes = EncryptionManager.Encrypt(packetDataBytes);
                if (packetDataBytes.Length == 0)
                {
                    Log.Error("Encryption resulted in a null!");
                    return null;
                }
            }
            ByteWriter writer = new ByteWriter();
            byte[] packetFull = packetHeaderBytes.Concat(packetDataBytes).ToArray();
            //Log.Debug($"Packet Size: Full (Raw): {packetBytes.Length}, Full (Processed): {packetFull.Length}. With Header Size: {packetFull.Length + 4}");
            writer.WriteInt(packetFull.Length);
            writer.Write(packetFull);
            int written = (int)writer.Length;
            packet.Size = written;
            //Log.Debug($"Send Packet: {packet}");
            if (written != (packetFull.Length + sizeof(int)))
            {
                Log.Error($"Trying to send corrupted size! {packet}");
                return null;
            }
            byte[] fullPacket = writer.Data;
            if (fullPacket.Length > Packet.MaxPacketSize)
            {
                Log.Error("Packet too large!");
                return null;
            }
            //Log.Debug($"Send packet: Full Size: {fullPacket.Length}, Hash: {fullPacket.GetHashSHA1()}");
            return fullPacket;
        }

        private void PacketSenderThreadMethod()
        {
            while (!_shuttingDown)
            {
                RawWriter();
            }
        }

        private void RawWriter()
        {
            if (NoPacketHandling)
            {
                return;
            }
            if (NoPacketSending)
            {
                return;
            }
            if (_manualPacketSend)
            {
                return;
            }
            SendNextPacketInternal();
        }

        private async Task RawWriterAsync()
        {
            if (NoPacketHandling)
            {
                return;
            }
            if (NoPacketSending)
            {
                return;
            }
            if (_manualPacketSend)
            {
                return;
            }
            await SendNextPacketInternalAsync();
        }

        #endregion

        #region Receiving

        protected Channel<ReadPacketInfo> _toReadPackets = Channel.CreateUnbounded<ReadPacketInfo>();

        /// <summary>
        /// Method handling all <see cref="NetworkTransport"/> reading IO.
        /// </summary>
        protected virtual void PacketReaderThreadMethod()
        {
            while (!_shuttingDown)
            {
                RawReader();
            }
        }

        /// <summary>
        /// Method which reads actual data and processes it from the Network I/O, this is a blocking, single read method, it will not attempt to keep reading if there is not data on the <see cref="Transport"/>.
        /// </summary>
        protected virtual void RawReader()
        {
            if (NoPacketHandling)
            {
                return;
            }
            if (!IsTransportConnected)
            {
                StopClient();
                return;
            }
            if (!Transport.DataAvailable)
            {
                return;
            }
            (byte[], Exception, IPEndPoint) packet = Transport.ReceivePacket();
            //bytesReceived += (ulong)packet.Item1.Length;
            if (packet.Item1 == null)
            {
                Log.Warning("Transport received a null byte array.");
                return;
            }
            MirrorRead(packet.Item1);
            DeserializeRetry(packet.Item1, packet.Item3);
        }

        protected virtual async Task RawReaderAsync()
        {
            if (NoPacketHandling)
            {
                return;
            }
            if (!IsTransportConnected)
            {
                StopClient();
                return;
            }
            //Its more efficient to allow the async system to just wait for data instead of returning early if no data exists.
            //if (!Transport.DataAvailable)
            //{
            //return;
            //}
            (byte[], Exception, IPEndPoint) packet = await Transport.ReceivePacketAsync();
            //bytesReceived += (ulong)packet.Item1.Length;
            if (packet.Item1 == null)
            {
                Log.Warning("Transport received a null byte array.");
                return;
            }
            await MirrorReadAsync(packet.Item1);
            DeserializeRetry(packet.Item1, packet.Item3);
        }

        protected virtual void DeserializeRetry(byte[] fullPacket, IPEndPoint endPoint)
        {
            for (int i = 0; i < MaxPacketDeserializationRetries; i++)
            {
                try
                {
                    Deserialize(fullPacket, endPoint);
                    break;
                }
                catch (Exception ex)
                {
                    PacketHeader header = Packet.ReadPacketHeader(fullPacket);
                    Log.Warning($"Packet Error! Error Count: {i}\n Header: {header}\nMessage: {ex}");
                    continue;
                }
            }
        }

        /// <summary>
        /// Called when deserializing the packet, preforms all functions needed to get the proper packet object and queue it for processing.
        /// </summary>
        /// <param name="fullPacket"></param>
        /// <param name="endpoint"></param>
        protected virtual void Deserialize(byte[] fullPacket, IPEndPoint endpoint)
        {
            //Log.Debug($"Read packet: Full Size: {fullPacket.Length}, Hash: {fullPacket.GetHashSHA1()}");
            //StringBuilder hex = new StringBuilder(fullPacket.Length * 2);
            //Log.Debug(hex.ToString());
            PacketHeader header = Packet.ReadPacketHeader(fullPacket);
            //Log.Debug($"Read packet: Full Size: {fullPacket.Length}, Header: {header}");
            //Log.Debug("Active Flags: " + string.Join(", ", header.Flags.GetActiveFlags()));
            //Log.Debug($"Inbound Packet Info, Size Of Full Packet: {header.Size}, Type: {header.Type}, Target: {header.NetworkIDTarget}, CustomPacketID: {header.CustomPacketID}");
            byte[] rawPacket = fullPacket;
            if (header.Size + sizeof(int) != fullPacket.Length)
            {
                throw new InvalidOperationException($"Packet Length in header ({header.Size}) and the actual read data ({fullPacket.Length}) don't match!");
            }
            byte[] packetHeaderBytes = fullPacket.Take(PacketHeader.HeaderLength).ToArray();
            byte[] packetDataBytes = fullPacket.Skip(PacketHeader.HeaderLength).ToArray();
            int currentEncryptionState = (int)EncryptionState;
            if (header.Flags.HasFlag(PacketFlags.SymmetricalEncrypted))
            {
                //Log.Debug("Trying to decrypt a packet using SYMMETRICAL encryption!");
                if (currentEncryptionState < (int)EncryptionState.SymmetricalReady)
                {
                    //Log.Error("Encryption cannot be done at this point: Not ready.");
                    return;
                }
                packetDataBytes = EncryptionManager.Decrypt(packetDataBytes);
            }
            if (header.Flags.HasFlag(PacketFlags.AsymmetricalEncrypted))
            {
                //Log.Debug("Trying to decrypt a packet using ASYMMETRICAL encryption!");
                if (currentEncryptionState < (int)EncryptionState.AsymmetricalReady)
                {
                    //Log.Error("Encryption cannot be done at this point: Not ready.");
                    return;
                }
                packetDataBytes = EncryptionManager.Decrypt(packetDataBytes, false);
            }
            if (header.Flags.HasFlag(PacketFlags.Compressed))
            {
                packetDataBytes = packetDataBytes.Decompress();
            }
            if (header.Size + sizeof(int) < fullPacket.Length)
            {
                Log.Warning($"Header provided size is less then the actual packet length! Header: {header.Size}, Actual Packet Size: {fullPacket.Length - sizeof(int)}");
            }
            //Log.Debug($"(RECEIVE) Header Bytes: {headerBytes.Length}, Body: {packetBytes.Length.ToString()}");
            fullPacket = packetHeaderBytes.Concat(packetDataBytes).ToArray();
            //StringBuilder hex1 = new StringBuilder(fullPacket.Length * 2);
            //Log.Debug("Raw Deserialized Packet: \n" + hex1.ToString());
            PacketRead?.Invoke(header, fullPacket);
            //Log.Debug($"Read Packet success: {header.ToString()}");
            if (ManualPacketHandle)
            {
                ReadPacketInfo packetInfo = new ReadPacketInfo()
                {
                    Header = header,
                    Data = fullPacket
                };
                _toReadPackets.Writer.WriteAsync(packetInfo).AsTask().Wait();
                PacketReadyToHandle?.Invoke(packetInfo.Header, packetInfo.Data);
            }
            else
            {
                HandlePacket(header, fullPacket);
            }
        }

        #region Handle Packets

        /// <summary>
        /// Only called on the server.
        /// </summary>
        protected virtual void HandleRemoteClient(PacketHeader header, byte[] data)
        {
            switch (header.Type)
            {
                case PacketType.PacketMapping:
                    Disconnect("Clients cannot sync Custom Packets.");
                    break;
                case PacketType.Authentication:
                    AuthenticationPacket authenticationPacket = new AuthenticationPacket();
                    authenticationPacket.Deserialize(data);
                    _ = Task.Run(() =>
                    {
                        if (AuthenticationProvider == null)
                        {
                            Log.Warning("Got an authentication request but not AuthenticationProvider is specified.");
                            return;
                        }
                        NetworkHandle handle = new NetworkHandle(this);
                        if (authenticationPacket.IsResult)
                        {
                            AuthenticationProvider.HandleAuthenticationResult(handle, authenticationPacket);
                            Authenticated = authenticationPacket.Result.Approved;
                        }
                        else
                        {
                            (AuthenticationResult, byte[]) result = AuthenticationProvider.Authenticate(handle, authenticationPacket);
                            AuthenticationPacket newPacket = new AuthenticationPacket
                            {
                                IsResult = true,
                                Result = result.Item1,
                                ExtraAuthenticationData = result.Item2
                            };
                            Send(newPacket);
                            Authenticated = newPacket.Result.Approved;
                        }
                    });
                    break;
                case PacketType.ClientToClient:
                    ClientToClientPacket clientToClientPacket = new ClientToClientPacket();
                    clientToClientPacket.Deserialize(data);
                    INetworkObject obj = NetworkManager.GetNetworkObjectByID(clientToClientPacket.NetworkIDTarget).Item1;
                    if (obj == null)
                    {
                        return;
                    }
                    NetworkClient owner = obj.GetOwner();
                    if (owner == null)
                    {
                        return;
                    }
                    owner.Send(clientToClientPacket);
                    break;
                case PacketType.KeepAlive:
                    KeepAlivePacket keepAlivePacket = new KeepAlivePacket();
                    keepAlivePacket.Deserialize(data);
                    DoLatency(keepAlivePacket);
                    break;
                case PacketType.Stream:
                    StreamPacket streamPacket = new StreamPacket();
                    streamPacket.Deserialize(data);
                    Streams.HandlePacket(streamPacket);
                    break;
                case PacketType.Custom:
                    NetworkManager.TriggerPacketListeners(header, data, this);
                    break;
                case PacketType.ObjectManage:
                    ObjectManagePacket objectManagePacket = new ObjectManagePacket();
                    objectManagePacket.Deserialize(data);
                    NetworkHandle networkHandle = new NetworkHandle(this, objectManagePacket);
                    try
                    {
                        NetworkManager.ModifyNetworkObjectLocal(objectManagePacket, networkHandle);
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex.ToString());
                        SendLog(ex.Message, LogSeverity.Error);
                    }
                    break;
                case PacketType.SyncVarUpdate:
                    SyncVarUpdatePacket syncVarUpdate = new SyncVarUpdatePacket();
                    syncVarUpdate.Deserialize(data);
                    try
                    {
                        NetworkManager.UpdateSyncVarsInternal(syncVarUpdate, this);
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex.ToString());
                        SendLog(ex.Message, LogSeverity.Error);
                    }
                    break;
                case PacketType.ConnectionStateUpdate:
                    ConnectionUpdatePacket connectionUpdatePacket = new ConnectionUpdatePacket();
                    connectionUpdatePacket.Deserialize(data);
                    if (connectionUpdatePacket.State == ConnectionState.Disconnected)
                    {
                        //ruh roh
                        NetworkErrorData errorData = new NetworkErrorData("Disconnected by local client. Reason: " + connectionUpdatePacket.Reason, false);
                        ConnectionError?.Invoke(errorData);
                        Log.Error($"Disconnecting {ClientID} for " + connectionUpdatePacket.Reason);
                        StopClient();
                    }
                    if (connectionUpdatePacket.State == ConnectionState.Handshake)
                    {
                        _connectionState = ConnectionState.Handshake;
                    }
                    if (connectionUpdatePacket.State == ConnectionState.Connected)
                    {
                        _connectionState = ConnectionState.Connected;
                        NetworkManager.SendConnectedPulse(this);
                    }
                    ClientConnectionStateChanged?.Invoke(this);
                    ConnectionStateUpdated?.Invoke(_connectionState);
                    break;
                case PacketType.ReadyStateUpdate:
                    ReadyStateUpdatePacket readyStateUpdatePacket = new ReadyStateUpdatePacket();
                    readyStateUpdatePacket.Deserialize(data);
                    if (NetworkServer.AllowClientSelfReady)
                    {
                        Ready = readyStateUpdatePacket.Ready;
                    }
                    break;
                case PacketType.ClientData:
                    ClientDataPacket clientDataPacket = new ClientDataPacket();
                    clientDataPacket.Deserialize(data);
                    if (clientDataPacket.Configuration.Protocol != NetworkServer.ProtocolConfiguration.Protocol)
                    {
                        Disconnect($"Server protocol mismatch. Expected: {NetworkServer.ProtocolConfiguration.Protocol} Got: {clientDataPacket.Configuration.Protocol}");
                        break;
                    }
                    if (clientDataPacket.Configuration.Version != NetworkServer.ProtocolConfiguration.Version)
                    {
                        Disconnect($"Server protocol mismatch. Expected: {NetworkServer.ProtocolConfiguration.Version} Got: {clientDataPacket.Configuration.Version}");
                        break;
                    }
                    ServerDataPacket serverDataPacket = new ServerDataPacket
                    {
                        YourClientID = _clientId,
                        Configuration = NetworkServer.ProtocolConfiguration,
                    };
                    RemoteAddHeaders(serverDataPacket);
                    SendImmediate(serverDataPacket);
                    if (NetworkServer.Config.EncryptionMode == ServerEncryptionMode.Required)
                    {
                        ServerBeginEncryption();
                    }
                    else if (NetworkServer.Config.DefaultReady && NetworkServer.Config.EncryptionMode == ServerEncryptionMode.Disabled)
                    {
                        Ready = true;
                    }
                    CurrentConnectionState = ConnectionState.Connected;
                    ClientIdUpdated?.Invoke();
                    break;
                case PacketType.NetworkInvocation:
                    NetworkInvocationPacket networkInvocationPacket = new NetworkInvocationPacket();
                    networkInvocationPacket.Deserialize(data);
                    try
                    {
                        NetworkManager.NetworkInvokeInternal(networkInvocationPacket, this);
                    }
                    catch (Exception ex)
                    {
                        Log.Warning($"Network Invocation Failed! Method Index: {networkInvocationPacket.MethodIndex}, Error: {ex}");
                        NetworkInvokationResultPacket errorPacket = new NetworkInvokationResultPacket
                        {
                            Success = false,
                            ErrorMessage = $"Method: {networkInvocationPacket.MethodIndex} Message: " + ex.Message,
                            Result = SerializedData.NullData,
                            CallbackID = networkInvocationPacket.CallbackID,
                            IgnoreResult = false
                        };
                        Send(errorPacket);
                    }
                    break;
                case PacketType.NetworkInvocationResult:
                    NetworkInvokationResultPacket networkInvocationResultPacket = new NetworkInvokationResultPacket();
                    networkInvocationResultPacket.Deserialize(data);
                    //Log.Debug($"NetworkInvocationResult: CallbackID: {networkInvocationResultPacket.CallbackID}, Success?: {networkInvocationResultPacket.Success}, Error Message: {networkInvocationResultPacket.ErrorMessage}");
                    NetworkManager.NetworkInvokeInternal(networkInvocationResultPacket, this);
                    break;
                case PacketType.Encryption:
                    EncryptionPacket encryptionPacket = new EncryptionPacket();
                    encryptionPacket.Deserialize(data);
                    //Log.Info($"Encryption request! Function {encryptionPacket.EncryptionFunction}");
                    switch (encryptionPacket.EncryptionFunction)
                    {
                        case EncryptionFunction.None:
                            break;
                        case EncryptionFunction.AsymmetricalKeySend:
                            EncryptionManager.OthersPublicKey = encryptionPacket.PublicKey;
                            EncryptionPacket gotYourPublicKey = new EncryptionPacket
                            {
                                EncryptionFunction = EncryptionFunction.AsymmetricalKeyReceive
                            };
                            Send(gotYourPublicKey);
                            EncryptionState = EncryptionState.AsymmetricalReady;
                            //Log.Info($"Got Asymmetrical Encryption Key, ID: {ClientID}");
                            EncryptionPacket sendSymKey = new EncryptionPacket
                            {
                                EncryptionFunction = EncryptionFunction.SymmetricalKeySend,
                                SymKey = EncryptionManager.SharedAesKey.Item1,
                                SymIV = EncryptionManager.SharedAesKey.Item2
                            };
                            Send(sendSymKey);
                            break;
                        case EncryptionFunction.SymmetricalKeySend:
                            Disconnect("Illegal encryption handshake: Cannot send own symmetry key, wait for server.");
                            break;
                        case EncryptionFunction.AsymmetricalKeyReceive:
                            ////Log.Info($"Client Got Asymmetrical Encryption Key, ID: {ClientID}");
                            break;
                        case EncryptionFunction.SymmetricalKeyReceive:
                            EncryptionState = EncryptionState.SymmetricalReady;
                            ////Log.Info($"Client Got Symmetrical Encryption Key, ID: {ClientID}");
                            EncryptionPacket updateEncryptionStateFinal = new EncryptionPacket
                            {
                                EncryptionFunction = EncryptionFunction.UpdateEncryptionStatus,
                                State = EncryptionState.Encrypted
                            };
                            Send(updateEncryptionStateFinal);
                            if (AuthenticationProvider != null && !AuthenticationProvider.ClientInitiate)
                            {
                                AuthenticationPacket AuthenticationPacket = AuthenticationProvider.BeginAuthentication();
                                Send(AuthenticationPacket);
                            }
                            Log.Success("Encryption Successful.");
                            if (NetworkServer.Config.DefaultReady == true)
                            {
                                Ready = true;
                            }
                            break;
                        default:
                            Log.Error($"Invalid Encryption function: {encryptionPacket.EncryptionFunction}");
                            break;
                    }
                    break;
                case PacketType.Message:
                    MessagePacket messagePacket = new MessagePacket();
                    messagePacket.Deserialize(data);
                    NetworkManager.OnMessageRecieved(new NetworkHandle(this), messagePacket);
                    break;
                default:
                    Log.Error($"Packet is not handled! Info: Type: {header.Type}");
                    Disconnect("Client Sent an Unknown packet with PacketID " + header.Type.ToString());
                    break;
            }
        }

        /// <summary>
        /// Only called on the client.
        /// </summary>
        protected virtual void HandleLocalClient(PacketHeader header, byte[] data)
        {
            switch (header.Type)
            {
                case PacketType.PacketMapping:
                    PacketMappingPacket packetMapping = new PacketMappingPacket();
                    packetMapping.Deserialize(data);
                    Dictionary<int, string> newPacketPairs = packetMapping.Mapping;
                    List<Type> homelessPackets = new List<Type>();
                    foreach (int i in newPacketPairs.Keys)
                    {
                        Type t = NetworkManager.AdditionalPacketTypes.Values.FirstOrDefault(x => x.FullName == newPacketPairs[i]);
                        if (t == null)
                        {
                            Log.Error($"Can't find packet with name {newPacketPairs[i]}, this will cause more errors later!");
                            continue;
                        }
                        if (NetworkManager.AdditionalPacketTypes.ContainsKey(i))
                        {
                            if (!NetworkManager.IsDynamicAllocatedPacket(t))
                            {
                                Log.Error("Tried to overwrite non-dynamic packet. Type: " + t.FullName);
                                continue;
                            }
                            if (!homelessPackets.Remove(t))
                            {
                                homelessPackets.Add(NetworkManager.AdditionalPacketTypes[i]);
                            }
                            NetworkManager.AdditionalPacketTypes[i] = t;
                        }
                        else
                        {
                            NetworkManager.AdditionalPacketTypes.Add(i, t);
                        }
                    }
                    string built = "\n";
                    foreach (int i in NetworkManager.AdditionalPacketTypes.Keys)
                    {
                        built += $"ID: {i}, Full Name: {NetworkManager.AdditionalPacketTypes[i].FullName}\n";
                    }
                    Log.Info("Finished re-writing dynamic packets: " + built);
                    break;
                case PacketType.AuthenticationStateUpdate:
                    AuthenticationStateUpdate authenticationStateUpdate = new AuthenticationStateUpdate();
                    authenticationStateUpdate.Deserialize(data);
                    _authenticated = authenticationStateUpdate.State;
                    AuthenticationStateChanged?.Invoke();
                    break;
                case PacketType.Authentication:
                    AuthenticationPacket authenticationPacket = new AuthenticationPacket();
                    authenticationPacket.Deserialize(data);
                    _ = Task.Run(() =>
                    {
                        if (AuthenticationProvider == null)
                        {
                            Log.Warning("Got an authentication request but not AuthenticationProvider is specified.");
                            return;
                        }
                        NetworkHandle handle = new NetworkHandle(this);
                        if (authenticationPacket.IsResult)
                        {
                            AuthenticationProvider.HandleAuthenticationResult(handle, authenticationPacket);
                        }
                        else
                        {
                            (AuthenticationResult, byte[]) result = AuthenticationProvider.Authenticate(handle, authenticationPacket);
                            AuthenticationPacket newPacket = new AuthenticationPacket
                            {
                                IsResult = true,
                                Result = result.Item1,
                                ExtraAuthenticationData = result.Item2
                            };
                            Send(newPacket);
                        }
                    });
                    break;
                case PacketType.ClientToClient:
                    ClientToClientPacket clientToClientPacket = new ClientToClientPacket();
                    clientToClientPacket.Deserialize(data);
                    if (Avatar == null)
                    {
                        return;
                    }
                    if (Avatar.NetworkID != clientToClientPacket.NetworkIDTarget)
                    {
                        return;
                    }
                    Avatar.ReceivePrivate(clientToClientPacket);
                    break;
                case PacketType.KeepAlive:
                    KeepAlivePacket keepAlivePacket = new KeepAlivePacket();
                    keepAlivePacket.Deserialize(data);
                    DoLatency(keepAlivePacket);
                    break;
                case PacketType.Stream:
                    StreamPacket streamPacket = new StreamPacket();
                    streamPacket.Deserialize(data);
                    Streams.HandlePacket(streamPacket);
                    break;
                case PacketType.Custom:
                    NetworkManager.TriggerPacketListeners(header, data, this);
                    break;
                case PacketType.ObjectManage:
                    ObjectManagePacket objectManagePacket = new ObjectManagePacket();
                    objectManagePacket.Deserialize(data);
                    NetworkHandle networkHandle = new NetworkHandle(this, objectManagePacket);
                    try
                    {
                        NetworkManager.ModifyNetworkObjectLocal(objectManagePacket, networkHandle);
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex.ToString());
                        SendLog(ex.Message, LogSeverity.Error);
                    }
                    break;
                case PacketType.SyncVarUpdate:
                    SyncVarUpdatePacket syncVarUpdate = new SyncVarUpdatePacket();
                    syncVarUpdate.Deserialize(data);
                    try
                    {
                        NetworkManager.UpdateSyncVarsInternal(syncVarUpdate, this);
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex.ToString());
                        SendLog(ex.Message, LogSeverity.Error);
                    }
                    break;
                case PacketType.ReadyStateUpdate:
                    ReadyStateUpdatePacket readyStateUpdatePacket = new ReadyStateUpdatePacket();
                    readyStateUpdatePacket.Deserialize(data);
                    _ready = readyStateUpdatePacket.Ready;
                    ReadyStateChanged?.Invoke(!_ready, _ready);
                    ClientReadyStateChanged?.Invoke(this);
                    NetworkManager.SendReadyPulse(this, Ready);
                    Log.Info("New Client Ready State: " + _ready.ToString());
                    break;
                case PacketType.ServerData:
                    ServerDataPacket serverDataPacket = new ServerDataPacket();
                    serverDataPacket.Deserialize(data);
                    _clientId = serverDataPacket.YourClientID;
                    Log.Prefix = $"[Client {_clientId}]";
                    Log.Info("New Client ID: " + _clientId.ToString());
                    string headerString = "";
                    foreach (string key in serverDataPacket.Headers.Keys)
                    {
                        headerString += $"{key}: {serverDataPacket.Headers[key]}, ";
                    }
                    Log.Info("Headers: " + headerString);
                    if (serverDataPacket.Configuration.Protocol != ClientConfiguration.Protocol || serverDataPacket.Configuration.Version != ClientConfiguration.Version)
                    {
                        Disconnect($"Server protocol mismatch. Expected: {ClientConfiguration} Got: {serverDataPacket.Configuration}");
                        break;
                    }
                    Log.Info(serverDataPacket.Configuration.ToString());
                    ClientIdUpdated?.Invoke();
                    break;
                case PacketType.ConnectionStateUpdate:
                    ConnectionUpdatePacket connectionUpdatePacket = new ConnectionUpdatePacket();
                    connectionUpdatePacket.Deserialize(data);
                    Log.Info("New connection state: " + connectionUpdatePacket.State.ToString());
                    if (connectionUpdatePacket.State == ConnectionState.Disconnected)
                    {
                        //ruh roh
                        NetworkErrorData errorData = new NetworkErrorData("Disconnected by remote client. Reason: " + connectionUpdatePacket.Reason, false);
                        ConnectionError?.Invoke(errorData);
                        Log.Error("Disconnected: " + connectionUpdatePacket.Reason);
                        StopClient();
                    }
                    if (connectionUpdatePacket.State == ConnectionState.Handshake)
                    {
                        _connectionState = ConnectionState.Handshake;
                    }
                    if (connectionUpdatePacket.State == ConnectionState.Connected)
                    {
                        _connectionState = ConnectionState.Connected;
                        NetworkManager.SendConnectedPulse(this);
                    }
                    ClientConnectionStateChanged?.Invoke(this);
                    ConnectionStateUpdated?.Invoke(_connectionState);
                    break;
                case PacketType.NetworkInvocation:
                    NetworkInvocationPacket networkInvocationPacket = new NetworkInvocationPacket();
                    networkInvocationPacket.Deserialize(data);
                    //Log.Debug($"Network Invocation: ObjectID: {networkInvocationPacket.NetworkObjectTarget}, Method: {networkInvocationPacket.MethodName}, Arguments Count: {networkInvocationPacket.Arguments.Count}");
                    try
                    {
                        NetworkManager.NetworkInvokeInternal(networkInvocationPacket, this);
                    }
                    catch (Exception ex)
                    {
                        Log.Warning($"Network Invocation Failed! Method Index:  {networkInvocationPacket.MethodIndex}, Error: {ex}");
                        NetworkInvokationResultPacket errorPacket = new NetworkInvokationResultPacket
                        {
                            Success = false,
                            ErrorMessage = $"Method: {networkInvocationPacket.MethodIndex} Message: " + ex.Message,
                            Result = SerializedData.NullData,
                            CallbackID = networkInvocationPacket.CallbackID,
                            IgnoreResult = false
                        };
                        Send(errorPacket);
                    }
                    break;
                case PacketType.NetworkInvocationResult:
                    NetworkInvokationResultPacket networkInvocationResultPacket = new NetworkInvokationResultPacket();
                    networkInvocationResultPacket.Deserialize(data);
                    //Log.Debug($"NetworkInvocationResult: CallbackID: {networkInvocationResultPacket.CallbackID}, Success?: {networkInvocationResultPacket.Success}, Error Message: {networkInvocationResultPacket.ErrorMessage}");
                    NetworkManager.NetworkInvokeInternal(networkInvocationResultPacket, this);
                    break;
                case PacketType.Encryption:
                    EncryptionPacket encryptionPacket = new EncryptionPacket();
                    encryptionPacket.Deserialize(data);
                    EncryptionPacket encryptionReceive = new EncryptionPacket();
                    //Log.Info($"Encryption request! Function {encryptionPacket.EncryptionFunction}");
                    switch (encryptionPacket.EncryptionFunction)
                    {
                        case EncryptionFunction.None:
                            break;
                        case EncryptionFunction.AsymmetricalKeySend:
                            EncryptionManager.OthersPublicKey = encryptionPacket.PublicKey;
                            EncryptionPacket gotYourPublicKey = new EncryptionPacket
                            {
                                EncryptionFunction = EncryptionFunction.AsymmetricalKeyReceive
                            };
                            ////Log.Info("Got Servers Public key, Sending mine.");
                            Send(gotYourPublicKey);
                            EncryptionState = EncryptionState.AsymmetricalReady;
                            encryptionReceive.PublicKey = EncryptionManager.MyPublicKey;
                            encryptionReceive.EncryptionFunction = EncryptionFunction.AsymmetricalKeySend;
                            Send(encryptionReceive);
                            break;
                        case EncryptionFunction.SymmetricalKeySend:
                            ////Log.Info($"Got servers symmetrical key.");
                            EncryptionManager.SharedAesKey = new Tuple<byte[], byte[]>(encryptionPacket.SymKey, encryptionPacket.SymIV);
                            EncryptionPacket gotYourSymmetricalKey = new EncryptionPacket
                            {
                                EncryptionFunction = EncryptionFunction.SymmetricalKeyReceive
                            };
                            Send(gotYourSymmetricalKey);
                            EncryptionState = EncryptionState.SymmetricalReady;
                            break;
                        case EncryptionFunction.AsymmetricalKeyReceive:
                            EncryptionState = EncryptionState.AsymmetricalReady;
                            //Log.Info("Server got my Asymmetrical key.");
                            break;
                        case EncryptionFunction.SymmetricalKeyReceive:
                            //Log.Error("Server should not be receiving my symmetrical key!");
                            break;
                        case EncryptionFunction.UpdateEncryptionStatus:
                            ////Log.Info($"Server updated my encryption state: {encryptionPacket.State.ToString()}");
                            EncryptionState = encryptionPacket.State;
                            if (encryptionPacket.State == EncryptionState.Encrypted)
                            {
                                Log.Success("Encryption Successful.");
                            }
                            if (AuthenticationProvider != null && AuthenticationProvider.ClientInitiate)
                            {
                                AuthenticationPacket authenticationPacket2 = AuthenticationProvider.BeginAuthentication();
                                Send(authenticationPacket2);
                            }
                            break;
                        default:
                            Log.Error($"Invalid Encryption function: {encryptionPacket.EncryptionFunction}");
                            break;
                    }
                    break;
                case PacketType.Message:
                    MessagePacket messagePacket = new MessagePacket();
                    messagePacket.Deserialize(data);
                    NetworkManager.OnMessageRecieved(new NetworkHandle(this), messagePacket);
                    break;
                default:
                    Log.Error($"Packet is not handled! Type: {header.Type}");
                    Disconnect("Server Sent an Unknown packet with PacketID " + header.Type.ToString());
                    break;
            }
        }

        protected virtual void HandlePacket(PacketHeader header, byte[] fullPacket)
        {
            if (CurrentClientLocation == ClientLocation.Remote)
            {
                HandleRemoteClient(header, fullPacket);
            }
            if (CurrentClientLocation == ClientLocation.Local)
            {
                HandleLocalClient(header, fullPacket);
            }
        }

        /// <summary>
        /// Handles the next <see cref="Packet"/> from the read queue. This method does nothing if <see cref="ManualPacketHandle"/> is false
        /// </summary>
        public void HandleNextPacket()
        {
            if (!ManualPacketHandle)
            {
                return;
            }
            if (_toReadPackets.Reader.TryRead(out ReadPacketInfo result))
            {
                HandlePacket(result.Header, result.Data);
            }
        }

        #endregion

        #endregion

        /// <summary>
        /// Reads the next packet and handles it. (Non-blocking)
        /// </summary>
        public void ReadNext()
        {
            RawReader();
            //Log.Debug("Reader ran");
        }

        public async Task ReadNextAsync()
        {
            await RawReaderAsync();
        }

        /// <summary>
        /// Writes the next packet. (Blocking)
        /// </summary>
        internal void WriteNext()
        {
            RawWriter();
            //Log.Debug("Writer ran");
        }

        /// <summary>
        /// Writes the next packet asynchronously.
        /// </summary>
        /// <returns></returns>
        internal async Task WriteNextAsync()
        {
            await RawWriterAsync();
        }

        #endregion

        #region Keep Alive / Latency

        private Task _latencyChecker;

        public void StartLatencyChecker()
        {
            if (_latencyChecker != null)
            {
                return;
            }

            _latencyChecker = Task.Run(async () =>
            {
#if NET8_0_OR_GREATER
                PeriodicTimer timer = new PeriodicTimer(TimeSpan.FromMilliseconds(MaxMSBeforeKeepAlive));
                while (!_shuttingDown && await timer.WaitForNextTickAsync())
                {
                    CheckLatency();
                }
                timer.Dispose();
#else
                Timer timer = new Timer((state) =>
                {
                    NetworkClient cl = state as NetworkClient;
                    if (cl._shuttingDown)
                    {
                        return;
                    }
                    cl.CheckLatency();
                }, this, TimeSpan.Zero, TimeSpan.FromMilliseconds(MaxMSBeforeKeepAlive));
                ClientStopped += () =>
                {
                    timer.Dispose();
                };
#endif
            });
        }

        long _latency = 0;

        DateTime _lastSent = DateTime.UtcNow;

        /// <summary>
        /// Performs the latency check. Obsolete, see <see cref="StartLatencyChecker"/>
        /// </summary>
        [Obsolete("This is handled automatically.")]
        protected virtual void DoLatencyCheck()
        {
            if (DateTime.UtcNow - _lastSent >= TimeSpan.FromMilliseconds(MaxMSBeforeKeepAlive))
            {
                CheckLatency();
            }
        }

        /// <summary>
        /// Updates the current latency.
        /// </summary>
        /// <param name="packet"></param>
        protected virtual void DoLatency(KeepAlivePacket packet)
        {
            _latency = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - packet.SendTime;
            InvokeLatencyChanged(_latency);
        }

        /// <summary>
        /// Forces the current <see cref="NetworkClient"/> to send a <see cref="KeepAlivePacket"/> and measure latency.
        /// </summary>
        public virtual void CheckLatency()
        {
            KeepAlivePacket packet = new KeepAlivePacket();
            Send(packet);
            _lastSent = DateTime.UtcNow;
        }

        #endregion

        #region Misc

        /// <summary>
        /// Forces the server to sync <see cref="CustomPacket"/>s by sending <see cref="PacketMappingPacket"/>s.
        /// </summary>
        public void ServerSyncPackets()
        {
            try
            {
                Dictionary<int, string> packets = NetworkManager.PacketPairsSerialized;
                while (packets.Count > 0)
                {
                    Dictionary<int, string> section = new Dictionary<int, string>();
                    for (int i = 0; i < Math.Min(10, packets.Count); i++)
                    {
                        KeyValuePair<int, string> keyPair = packets.First();
                        packets.Remove(keyPair.Key);
                        section.Add(keyPair.Key, keyPair.Value);
                    }
                    PacketMappingPacket packetMapping = new PacketMappingPacket()
                    {
                        Mapping = section,
                    };
                    Send(packetMapping);
                }
            }
            catch (Exception e)
            {
                Log.Error($"Unable to sync custom packets! \n{e}");
            }
        }

        /// <summary>
        /// Forces the server to sync <see cref="CustomPacket"/>s by sending <see cref="PacketMappingPacket"/>s. This is done async.
        /// </summary>
        public async void ServerSyncPacketsAsync()
        {
            await Task.Run(() =>
            {
                try
                {
                    Dictionary<int, string> packets = NetworkManager.PacketPairsSerialized;
                    while (packets.Count > 0)
                    {
                        Dictionary<int, string> section = new Dictionary<int, string>();
                        for (int i = 0; i < Math.Min(10, packets.Count); i++)
                        {
                            KeyValuePair<int, string> keyPair = packets.First();
                            packets.Remove(keyPair.Key);
                            section.Add(keyPair.Key, keyPair.Value);
                        }
                        PacketMappingPacket packetMapping = new PacketMappingPacket()
                        {
                            Mapping = section,
                        };
                        Send(packetMapping);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error($"Unable to sync packet pairs!\n{ex}");
                }
            });
        }

        /// <summary>
        /// Sends a log message to the other side of the <see cref="NetworkTransport"/>.
        /// </summary>
        /// <param name="message"></param>
        /// <param name="severity"></param>
        public void SendLog(string message, LogSeverity severity)
        {
            NetworkInvokeOnClient((Action<NetworkHandle, string, int>)GetError, new object[] { message, (int)severity });
        }

        [NetworkInvokable(NetworkDirection.Any)]
        private void GetError(NetworkHandle handle, string message, int level)
        {
            Log.Any("[From Peer]: " + message, (LogSeverity)level);
        }

        private void OnReadyStateChanged(bool oldState, bool newState)
        {
            if (!Ready)
            {
                return;
            }
            if (AutoSync)
            {
                ServerSyncNetworkObjects();
            }
            if (AutoAssignAvatar)
            {
                ServerAutoSpecifyAvatar();
            }
            StartLatencyChecker();
        }

        /// <summary>
        /// Uses <see cref="NetworkServer.ClientAvatar"/> and a <see cref="NetworkObjectSpawner"/> to create and spawn a <see cref="INetworkAvatar"/>. This method differs from <see cref="ServerSpecifyAvatar(INetworkAvatar)"/> as it creates the avatar as well.
        /// </summary>
        public void ServerAutoSpecifyAvatar()
        {
            if (NetworkServer.ClientAvatar == null)
            {
                return;
            }
            else if (!NetworkServer.ClientAvatar.GetInterfaces().Contains(typeof(INetworkAvatar)))
            {
                Log.Error($"ClientAvatar specified in the NetworkServer does not specify interface INetworkAvatar.");
                return;
            }
            INetworkObject result = null;
            NetworkObjectSpawner spawner = NetworkManager.GetBestSpawner(NetworkServer.ClientAvatar);
            if (spawner != null)
            {
                result = (INetworkObject)spawner.Spawner.Invoke(null, new NetworkHandle(this));
            }
            else
            {
                result = (INetworkObject)Activator.CreateInstance(NetworkServer.ClientAvatar);
            }
            if (result != null)
            {
                ServerSpecifyAvatar((INetworkAvatar)result);
            }
        }

        /// <summary>
        /// Forces the server to begin syncing <see cref="INetworkObject"/>s. This is done async, so your changed may or may not be accepted if you decide to change anything after this method is called. At least not by this <see cref="Task"/>.
        /// </summary>
        public async void ServerSyncNetworkObjectsAsync()
        {
            await Task.Run(() =>
            {
                try
                {
                    List<INetworkObject> objects = NetworkManager.GetNetworkObjects().Where(x => x.Spawnable).ToList();
                    objects.Sort((x, y) =>
                    {
                        return x.SpawnPriority - y.SpawnPriority;
                    });
                    NetworkInvokeOnClient((Action<NetworkHandle, int>)OnSyncBegin, new object[] { objects.Count });
                    foreach (INetworkObject @object in objects)
                    {
                        @object.NetworkSpawn(this);
                        @object.OnSync(this);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("NetworkObject sync ASYNC failed. \n" + ex);
                }
            });
        }

        /// <summary>
        /// Forces the server to begin syncing <see cref="INetworkObject"/>s.
        /// </summary>
        public void ServerSyncNetworkObjects()
        {
            List<INetworkObject> objects = NetworkManager.GetNetworkObjects().Where(x => x.Spawnable).ToList();
            objects.Sort((x, y) =>
            {
                return x.SpawnPriority - y.SpawnPriority;
            });
            NetworkInvokeOnClient((Action<NetworkHandle, int>)OnSyncBegin, new object[] { objects.Count });
            foreach (INetworkObject @object in objects)
            {
                @object.NetworkSpawn(this);
                @object.OnSync(this);
            }
        }

        [NetworkInvokable(Direction = NetworkDirection.Server)]
        private void OnSyncBegin(NetworkHandle handle, int objCount)
        {
            Log.Info("Total of Network Objects that will be spawned automatically: " + objCount);
        }

        /// <summary>
        /// Overrides an existing <see cref="INetworkAvatar"/> on the local and remote client. if the <see cref="INetworkAvatar"/> is not spawned, it will be. If <see cref="INetworkObject.ObjectVisibilityMode"/> (<see cref="INetworkObject"/> is the parent interface for <see cref="INetworkAvatar"/>) is <see cref="ObjectVisibilityMode.ServerOnly"/>, it will be reset to <see cref="ObjectVisibilityMode.Everyone"/>. The <see cref="INetworkObject.OwnershipMode"/> will be set to <see cref="OwnershipMode.Client"/> as well as the <see cref="INetworkObject.OwnerClientID"/>. All of these changes will not generate additional packets.
        /// </summary>
        /// <param name="avatar"></param>
        public void ServerSpecifyAvatar(INetworkAvatar avatar)
        {
            //NetworkManager.AddNetworkObject(avatar);
            avatar.OwnerClientID = ClientID;
            avatar.OwnershipMode = OwnershipMode.Client;
            if (avatar.ObjectVisibilityMode == ObjectVisibilityMode.ServerOnly)
            {
                avatar.ObjectVisibilityMode = ObjectVisibilityMode.Everyone;
            }
            avatar.NetworkSpawn();
            NetworkInvokeOnClient((Action<NetworkHandle, int>)GetClientAvatar, avatar.NetworkID);
            Log.Info($"Avatar Specify: {avatar.NetworkID}");
            _avatar = avatar;
        }

        [NetworkInvokable(Direction = NetworkDirection.Server)]
        private void GetClientAvatar(NetworkHandle handle, int id)
        {
            Log.Info("New Client avatar has been specified. ID: " + id);
            (INetworkObject, NetworkObjectData) result = NetworkManager.GetNetworkObjectByID(id);
            if (result.Item1 == null)
            {
                Log.Error("Got a client avatar, can't find the ID? ID: " + id);
                return;
            }
            Avatar = (INetworkAvatar)result.Item1;
        }

        #endregion

        #region Channels

        public event EventHandler<ChannelOpenRequest> OnChannelOpen;

        /// <summary>
        /// Called when a <see cref="NetworkChannel"/> has been opened and is ready to use.
        /// </summary>
        public event Action<NetworkChannel> ChannelOpened;

        /// <summary>
        /// Called when a <see cref="NetworkChannel"/> is closed.
        /// </summary>
        public event Action<NetworkChannel> ChannelClosed;

        /// <summary>
        /// Called when a <see cref="NetworkChannel"/> fails to be opened.
        /// </summary>
        public event Action<string> ChannelOpenFailed;

        private readonly List<int> _expectingChannels = new List<int>();

        private readonly object _expectingChannelLock = new object();

        /// <summary>
        /// Current list of opened and not opened <see cref="NetworkChannel"/>s.
        /// </summary>
        public List<NetworkChannel> Channels { get; } = new List<NetworkChannel>();

        private readonly object _channelLock = new object();

        private int _channelCounter = 0;

        /// <summary>
        /// Starts the process of openeing a <see cref="NetworkChannel"/>.
        /// </summary>
        public void OpenChannel(ChannelFlags flags = ChannelFlags.All)
        {
            if (CurrentClientLocation == ClientLocation.Remote)
            {
                NetworkInvokeOnClient((Action<NetworkHandle, ChannelFlags>)RpcServerRequestChannel, flags);
                Task.Run(async () =>
                {
                    int counter = 0;
                    counter = _channelCounter + 1;
                    // Wait 3 seconds before assuming we failed to establish a channel.
                    await Task.Delay(1000 * 3);
                    if (counter == _channelCounter)
                    {
                        ChannelOpenFailed?.Invoke("Unknown");
                    }
                });
            }
            else
            {
                _ = Task.Run(() =>
                {
                    int passkey = BitConverter.ToInt32(Utils.GenerateRandomBytes(sizeof(int)), 0);
                    NetworkTransport transport = (NetworkTransport)Activator.CreateInstance(Transport.GetType());
                    string serverExpecting = NetworkInvokeBlockingOnClient<string>((Func<NetworkHandle, int, ChannelFlags, string>)RpcExpectConnectionWithPasskey, 5000, passkey, flags);
                    if (serverExpecting != null)
                    {
                        Log.Error($"Server rejected channel attempt with error: {serverExpecting}");
                        ChannelOpenFailed?.Invoke(serverExpecting);
                        return;
                    }
                    InitialConnectionDatagram datagram = new InitialConnectionDatagram()
                    {
                        ClientId = this.ClientID,
                        ConnectionMode = InitialConnectionDatagram.Mode.Channel,
                        PassKey = passkey,
                    };
                    Exception ex = transport.Connect(ConnectedHostname, ConnectedPort);
                    if (ex != null)
                    {
                        Log.Error($"Failed to connect channel to the server: {ex}");
                        ChannelOpenFailed?.Invoke(ex.Message);
                        return;
                    }
                    lock (_channelLock)
                    {
                        ChannelIdentity identity = new ChannelIdentity()
                        {
                            Id = _channelCounter++,
                            Flags = flags,
                        };
                        ByteWriter hello = datagram.Serialize();
                        byte[] identityBytes = identity.Serialize().Data;
                        hello.Write(identityBytes);
                        transport.Send(hello.Data);
                        (byte[], Exception, IPEndPoint) reply = transport.ReceivePacket();
                        if (reply.Item2 != null)
                        {
                            Log.Error("Failed to open transport due to IO Error:\n" + reply.Item2.ToString());
                            ChannelOpenFailed?.Invoke(reply.Item2.Message);
                            return;
                        }
                        else
                        {
                            ByteReader reader = new ByteReader(reply.Item1);
                            ChannelIdentity returnedIdentity = reader.ReadPacketSerialized<ChannelIdentity>();
                            Log.Info($"Channel {returnedIdentity.Id} opened.");
                        }
                        NetworkChannel channel = new NetworkChannel(transport, identity);
                        Channels.Add(channel);
                        channel.Open = true;
                        ChannelOpened?.Invoke(channel);
                    }
                });
            }
        }

        /// <summary>
        /// Attempts to open a <see cref="NetworkChannel"/>.
        /// </summary>
        /// <param name="token"></param>
        /// <returns>
        /// <see langword="null"/> if the channel failed to open or a <see cref="NetworkChannel"/> if opening suceeded.
        /// </returns>
        public Task<NetworkChannel> OpenChannelAsync(ChannelFlags flags = ChannelFlags.All, CancellationToken token = default)
        {
            TaskCompletionSource<NetworkChannel> tcs = new TaskCompletionSource<NetworkChannel>(TaskCreationOptions.None);
            CancellationTokenRegistration registration = default;

            if (token.CanBeCanceled)
            {
                registration = token.Register(() =>
                {
                    tcs.TrySetCanceled(token);
                });
            }

            ChannelOpenFailed += (str) =>
            {
                tcs.SetResult(null);
            };
            ChannelOpened += (chnnl) =>
            {
                tcs.SetResult(chnnl);
            };
            OpenChannel(flags);
            return tcs.Task;
        }

        public void CloseChannel(int id)
        {
            NetworkChannel channel = Channels.FirstOrDefault(x => x.Id == id);
            if (channel == null)
            {
                Log.Error("Tried closing a channel that doesn't exist.");
                return;
            }
            _ = Task.Run(() =>
            {
                Log.Info($"Try close channel {id}");
                bool result = NetworkInvokeBlockingOnClient<bool>((Func<NetworkHandle, int, bool>)RpcChannelClose, 5000f, id);
                if (!result)
                {
                    Log.Warning("Channel could not be closed by remote peer, closing forcibly.");
                    channel.Close();
                }
                Log.Info($"Channel {id} closed.");
                lock (_channelLock)
                {
                    Channels.Remove(channel);
                }
                ChannelClosed?.Invoke(channel);
            });
        }

        /// <summary>
        /// Attempts to close a <see cref="NetworkChannel"/>.
        /// </summary>
        /// <param name="id"></param>
        /// <param name="token"></param>
        /// <returns>
        /// Always returns <see langword="true"/> for .NET Framework 4.8 reasons.
        /// </returns>
        public Task<bool> CloseChannelAsync(int id, CancellationToken token = default)
        {
            TaskCompletionSource<bool> tcs = new TaskCompletionSource<bool>(TaskCreationOptions.None);
            CancellationTokenRegistration registration = default;

            if (token.CanBeCanceled)
            {
                registration = token.Register(() =>
                {
                    tcs.TrySetCanceled(token);
                });
            }

            ChannelClosed += (chnnl) =>
            {
                if (chnnl.Id == id)
                {
                    tcs.SetResult(true);
                }
            };
            CloseChannel(id);
            return tcs.Task;
        }

        [NetworkInvokable]
        private bool RpcChannelClose(NetworkHandle handle, int id)
        {
            Log.Info($"Closing channel {id}");
            lock (_channelLock)
            {
                NetworkChannel channel = Channels.FirstOrDefault(x => x.Id == id);
                if (channel == null)
                {
                    Log.Error($"Channel {id} doesn't exist.");
                    return false;
                }
                channel.Close();
                Channels.Remove(channel);
                ChannelClosed?.Invoke(channel);
            }
            Log.Info($"Channel {id} closed.");
            return true;
        }

        internal void ChannelOpening(NetworkTransport transport, ChannelIdentity identity, int passkey)
        {
            lock (_expectingChannelLock)
            {
                if (!_expectingChannels.Contains(passkey))
                {
                    Log.Error($"Not expecting {passkey} as a passkey.");
                    return;
                }
                else
                {
                    _expectingChannels.Remove(passkey);
                }
            }
            Log.Info($"Opening channel. ID: {identity.Id}");
            NetworkChannel channel = new NetworkChannel(transport, identity);
            ByteWriter writer = new ByteWriter();
            writer.WritePacketSerialized<ChannelIdentity>(identity);
            transport.Send(writer.Data);
            lock (_channelLock)
            {
                Channels.Add(channel);
            }
            ChannelOpened?.Invoke(channel);
        }

        [NetworkInvokable(Direction = NetworkDirection.Server)]
        private void RpcServerRequestChannel(NetworkHandle handle, ChannelFlags flags)
        {
            _ = Task.Run(() =>
            {
                OpenChannel(flags);
            });
        }

        [NetworkInvokable(Direction = NetworkDirection.Client)]
        private string RpcExpectConnectionWithPasskey(NetworkHandle handle, int passkey, ChannelFlags flags)
        {
            Log.Info("Client said a channel will be opened.");
            ChannelOpenRequest request = new ChannelOpenRequest()
            {
                ChannelFlags = flags,
                Client = this,
            };
            OnChannelOpen?.Invoke(this, request);
            if (!request.Accepted)
            {
                Log.Info($"Rejected channel with reason: {request.Message}");
                return request.Message;
            }
            lock (_expectingChannelLock)
            {
                _expectingChannels.Add(passkey);
            }
            return null; ;
        }

        #endregion
    }

    public struct InitialConnectionDatagram : IByteSerializable
    {
        public Mode ConnectionMode;

        public int ClientId;

        public int PassKey;

        public ByteReader Deserialize(byte[] data)
        {
            ByteReader reader = new ByteReader(data);
            ConnectionMode = (Mode)reader.ReadByte();
            ClientId = reader.ReadInt();
            PassKey = reader.ReadInt();
            return reader;
        }

        public int GetLength()
        {
            return sizeof(byte) + sizeof(int) + sizeof(int);
        }

        public ByteWriter Serialize()
        {
            ByteWriter writer = new ByteWriter();
            writer.WriteByte((byte)ConnectionMode);
            writer.WriteInt(ClientId);
            writer.WriteInt(PassKey);
            return writer;
        }

        public enum Mode : byte
        {
            Client = 0,
            Channel = 1,
        }
    }

    /// <summary>
    /// Represents a partially proccessed packet.
    /// </summary>
    public struct ReadPacketInfo
    {
        public PacketHeader Header;
        public byte[] Data;
    }

    /// <summary>
    /// Represents error data.
    /// </summary>
    public struct NetworkErrorData
    {
        public string Error { get; private set; }
        public bool IsConnected { get; private set; }

        public NetworkErrorData(string error, bool isConnected)
        {
            Error = error;
            IsConnected = isConnected;
        }

        public override string ToString()
        {
            return "Is Connected: " + IsConnected + " Error: " + Error;
        }
    }
}
