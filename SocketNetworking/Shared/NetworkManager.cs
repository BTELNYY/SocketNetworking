using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using SocketNetworking.Client;
using SocketNetworking.Misc;
using SocketNetworking.Server;
using SocketNetworking.Shared.Attributes;
using SocketNetworking.Shared.Exceptions;
using SocketNetworking.Shared.Messages;
using SocketNetworking.Shared.NetworkObjects;
using SocketNetworking.Shared.PacketSystem;
using SocketNetworking.Shared.PacketSystem.Packets;
using SocketNetworking.Shared.Serialization;
using SocketNetworking.Shared.SyncVars;

namespace SocketNetworking.Shared
{
    /// <summary>
    /// The <see cref="NetworkManager"/> class handles everything related to persistent data within the server client relationship. It does not handle any client specific logic.
    /// </summary>
    public class NetworkManager
    {
        /// <summary>
        /// <see cref="NetworkManager"/> <see cref="SocketNetworking.Log"/> instance.
        /// </summary>
        public static Log Log { get; private set; } = new Log("[Network Manager]");

        /// <summary>
        /// Types of arguments that packet listener methods are allowed to have.
        /// </summary>
        public static readonly Type[] AcceptedMethodArguments = new Type[]
        {
            typeof(CustomPacket),
            typeof(NetworkHandle),
        };



        public static readonly Dictionary<int, Type> AdditionalPacketTypes = new Dictionary<int, Type>();

        private static readonly Dictionary<Type, int> _packetCache = new Dictionary<Type, int>();

        private static readonly List<Type> _dynamicAllocatedPackets = new List<Type>();

        /// <summary>
        /// Determines if the <see cref="Packet"/> is dynamically or statically allocated (for IDs)
        /// </summary>
        /// <param name="packetType"></param>
        /// <returns></returns>
        public static bool IsDynamicAllocatedPacket(Type packetType)
        {
            return _packetCache.ContainsKey(packetType);
        }

        public static Dictionary<int, string> PacketPairsSerialized
        {
            get
            {
                Dictionary<int, string> dict = new Dictionary<int, string>();
                foreach (int i in AdditionalPacketTypes.Keys)
                {
                    dict.Add(i, AdditionalPacketTypes[i].FullName);
                }
                return dict;
            }
        }

        /// <summary>
        /// Finds the next empty <see cref="int"/> ID for <see cref="CustomPacket"/>s.
        /// </summary>
        /// <param name="packet"></param>
        /// <returns></returns>
        /// <exception cref="CustomPacketCollisionException"></exception>
        public static int GetAutoPacketID(CustomPacket packet)
        {
            if (_packetCache.ContainsKey(packet.GetType()))
            {
                return _packetCache[packet.GetType()];
            }
            else
            {
                int newId = AdditionalPacketTypes.Keys.GetFirstEmptySlot();
                if (AdditionalPacketTypes.TryGetValue(newId, out Type value) && value == packet.GetType())
                {
                    throw new CustomPacketCollisionException(newId, packet.GetType(), value.GetType());
                }
                _packetCache.Add(packet.GetType(), newId);
                _dynamicAllocatedPackets.Add(packet.GetType());
                //AdditionalPacketTypes.Add(newId, packet.GetType());
                return newId;
            }
        }

        /// <summary>
        /// Determines where the current application is running. 
        /// </summary>
        public static ClientLocation WhereAmI
        {
            get
            {
                if (NetworkServer.Active)
                {
                    if (NetworkServer.Clients.Any(x => x.CurrentClientLocation == ClientLocation.Remote))
                    {
                        return ClientLocation.Remote;
                    }
                    if (NetworkServer.Clients.Any(x => x.CurrentClientLocation == ClientLocation.Local))
                    {
                        Log.Error("Both server and several local clients are active, can't determine network location.");
                        return ClientLocation.Unknown;
                    }
                }
                else
                {
                    if (NetworkClient.Clients.Any(x => x.CurrentClientLocation == ClientLocation.Remote))
                    {
                        Log.Error("There are active remote clients even though the server is closed, these clients will now be terminated.");
                        foreach (NetworkClient x in NetworkClient.Clients)
                        {
                            if (x.CurrentClientLocation == ClientLocation.Local)
                            {
                                continue;
                            }
                            x.StopClient();
                        }
                    }
                    if (NetworkClient.Clients.Count != 0)
                    {
                        return ClientLocation.Local;
                    }
                }
                return ClientLocation.Unknown;
            }
        }

        /// <summary>
        /// Returns the <see cref="NetworkDirection"/> based on <see cref="WhereAmI"/>.
        /// </summary>
        public static NetworkDirection WhereAmIDirection
        {
            get
            {
                return LocationToDirection(WhereAmI);
            }
        }

        public static NetworkDirection LocationToDirection(ClientLocation location)
        {
            return (NetworkDirection)location;
        }

        public static Dictionary<Type, Type> TypeToTypeWrapper { get; } = new Dictionary<Type, Type>();

        private readonly static ConcurrentDictionary<ulong, Assembly> _assemblyNames = new ConcurrentDictionary<ulong, Assembly>();

        internal static bool HasAssemblyHash(Assembly assembly)
        {
            ulong hash = assembly.FullName.GetULongStringHash();
            if (!_assemblyNames.ContainsKey(hash))
            {
                return false;
            }
            return true;
        }

        internal static Assembly GetAssemblyFromHash(ulong hash)
        {
            if (_assemblyNames.TryGetValue(hash, out Assembly value))
            {
                return value;
            }
            return null;
        }

        internal static ulong GetHashFromAssembly(Assembly assembly)
        {
            ulong hash = assembly.FullName.GetULongStringHash();
            if (!_assemblyNames.ContainsKey(hash))
            {
                _assemblyNames.TryAdd(hash, assembly);
            }
            return hash;
        }

        /// <summary>
        /// Imports the library to the library.
        /// </summary>
        [Obsolete("Method should not be used.")]
        public static void ImportSelf()
        {
            ImportAssembly(Assembly.GetExecutingAssembly());
        }

        /// <summary>
        /// Imports the target assembly, caching: <see cref="ITypeWrapper{T}"/>s, any methods with <see cref="NetworkInvokable"/> (which are on a class with <see cref="INetworkObject"/> implemented) and any <see cref="CustomPacket"/>s  
        /// </summary>
        /// <param name="target"></param>
        public static void ImportAssembly(Assembly target)
        {
            ImportCustomPackets(target);
            List<Type> applicableTypes = target.GetTypes().Where(x => x.IsSubclassDeep(typeof(NetworkClient)) || x.GetInterfaces().Contains(typeof(INetworkObject)) || x.GetInterfaces().Contains(typeof(ITypeWrapper))).ToList();
            Log.Debug($"Importing Assembly! Name: {target.GetName().Name}, Valid Types: {applicableTypes.Count}");
            foreach (Type t in applicableTypes)
            {
                NetworkObjectData data = GetNetworkObjectData(t);
                if (data == null)
                {
                    continue;
                }
                _preCache.Add(data);
            }
            GetHashFromAssembly(target);
        }

        /// <summary>
        /// Imports types from the given list. Does not import unsupported types.
        /// </summary>
        /// <param name="types"></param>
        public static void ImportTypes(IEnumerable<Type> types)
        {
            foreach (Type t in types.Where(x => x.IsSubclassDeep(typeof(NetworkClient)) || x.GetInterfaces().Contains(typeof(INetworkObject)) || x.GetInterfaces().Contains(typeof(ITypeWrapper))).ToList())
            {
                NetworkObjectData data = GetNetworkObjectData(t);
                if (data == null)
                {
                    continue;
                }
                _preCache.Add(data);
            }
        }

        /// <summary>
        /// Scans the provided assembly for all types with the <see cref="PacketDefinition"/> Attribute, then loads them into a dictionary so that the library can call methods on your network objects.
        /// </summary>
        /// <param name="assembly">
        /// The <see cref="Assembly"/> which to scan.
        /// </param>
        /// <exception cref="CustomPacketCollisionException">
        /// Thrown when 2 or more packets collide by attempting to register themselves on the same PacketID.
        /// </exception>
        public static void ImportCustomPackets(Assembly assembly)
        {
            List<Type> types = assembly.GetTypes().Where(x => x.IsSubclassOf(typeof(CustomPacket))).ToList();
            types = types.Where(x => x.GetCustomAttribute(typeof(PacketDefinition)) != null).ToList();
            ImportCustomPackets(types);
        }

        /// <summary>
        /// Adds a list of custom packets to the additional packets dictionary. Note that all packets provided must be instances and they must all have the <see cref="PacketDefinition"/> attribute.
        /// </summary>
        /// <param name="packets">
        /// List of <see cref="CustomPacket"/>s to add.
        /// </param>
        /// <exception cref="CustomPacketCollisionException"></exception>
        public static void ImportCustomPackets(List<CustomPacket> packets)
        {
            foreach (CustomPacket packet in packets)
            {
                if (packet.GetType().GetCustomAttribute(typeof(PacketDefinition)) == null)
                {
                    Log.Warning($"Custom packet {packet.GetType().Name} does not implement attribute {nameof(PacketDefinition)} it will be ignored.");
                    continue;
                }
                if (AdditionalPacketTypes.ContainsKey(packet.CustomPacketID))
                {
                    if (AdditionalPacketTypes[packet.CustomPacketID].GetType() == packet.GetType())
                    {
                        Log.Warning("Trying to register a duplicate packet. Type: " + packet.GetType().FullName);
                        return;
                    }
                    else
                    {
                        throw new CustomPacketCollisionException(packet.CustomPacketID, AdditionalPacketTypes[packet.CustomPacketID], packet.GetType());
                    }
                }
                Log.Debug($"Adding custom packet with ID {packet.CustomPacketID} and name {packet.GetType().Name}");
                AdditionalPacketTypes.Add(packet.CustomPacketID, packet.GetType());
            }
        }

        /// <summary>
        /// Adds packets from type list to the additional packets dictionary. Note that all packets must inherit from <see cref="CustomPacket"/> and have the <see cref="PacketDefinition"/> attribute.
        /// </summary>
        /// <param name="importedTypes">
        /// List of <see cref="Type"/>s which meet criteria (Inherit from <see cref="CustomPacket"/> and have the <see cref="PacketDefinition"/> attribute) to add.
        /// </param>
        /// <exception cref="CustomPacketCollisionException"></exception>
        public static void ImportCustomPackets(List<Type> importedTypes)
        {
            List<Type> types = importedTypes.Where(x => x.IsSubclassOf(typeof(CustomPacket))).ToList();
            types = types.Where(x => x.GetCustomAttribute(typeof(PacketDefinition)) != null).ToList();
            foreach (Type type in types)
            {
                CustomPacket packet = (CustomPacket)Activator.CreateInstance(type);
                int customPacketId = packet.CustomPacketID;
                if (customPacketId == -1)
                {
                    customPacketId = GetAutoPacketID(packet);
                    Log.Debug($"Packet {packet.GetType().Name} has a custom packet ID of -1. Assuming automatic ID assignment. You better PRAY this works the same on the peers. New ID: {customPacketId}");
                }
                if (AdditionalPacketTypes.ContainsKey(customPacketId))
                {
                    if (AdditionalPacketTypes[customPacketId] == type)
                    {
                        Log.Warning("Trying to register a duplicate packet. Type: " + type.FullName);
                        return;
                    }
                    else
                    {
                        throw new CustomPacketCollisionException(customPacketId, AdditionalPacketTypes[customPacketId], type);
                    }
                }
                Log.Debug($"Adding custom packet with ID {customPacketId} and name {type.Name}");
                AdditionalPacketTypes.Add(customPacketId, type);
            }
        }

        /// <summary>
        /// Gets the type of the custom packet based on the ID
        /// </summary>
        /// <param name="id">
        /// The <see cref="int"/> ID of the custom Packet
        /// </param>
        /// <returns>
        /// The Custom Packets <see cref="Type"/> or <see cref="null"/> if the ID is unused.
        /// </returns>
        public static Type GetCustomPacketByID(int id)
        {
            if (AdditionalPacketTypes.TryGetValue(id, out Type value))
            {
                return value;
            }
            else
            {
                return null;
            }
        }

        #region Network Objects

        private static readonly ConcurrentDictionary<INetworkObject, NetworkObjectData> _networkObjects = new ConcurrentDictionary<INetworkObject, NetworkObjectData>();

        private static readonly List<NetworkObjectData> _preCache = new List<NetworkObjectData>();

        internal static void OnMessageRecieved(NetworkHandle handle, MessagePacket packet)
        {
            if (WhereAmI == ClientLocation.Remote)
            {
                packet.Message.SenderIsAuthority = false;
                if (packet.Message.Source.OwnerClientID != handle.ClientID)
                {
                    throw new SecurityException("Tried to send message from object client does not own.");
                }
                if (!packet.Message.Destination.CheckVisibility(handle.Client))
                {
                    throw new SecurityException("Tried to send message to object client cannot see.");
                }
            }
            if (!_networkObjects.TryGetValue(packet.Message.Destination, out NetworkObjectData data))
            {
                Log.Error("Network object not found!");
                return;
            }
            Type targetType = packet.Message.DataObject.GetType();
            if (!data.MessageListeners.ContainsKey(targetType))
            {
                Log.Error("No message listener found.");
                return;
            }
            foreach (Delegate item in data.MessageListeners[targetType])
            {
                item.DynamicInvoke(packet.Message);
            }
        }

        public static void SendMessage<T>(NetworkClient client, INetworkObject from, INetworkObject to, T data)
        {
            if (from.OwnerClientID != client.ClientID)
            {
                throw new SecurityException("You cannot send messages from objects you do not own.");
            }
            NetworkMessage<T> msg = new NetworkMessage<T>(from, to, WhereAmI == ClientLocation.Remote, data);
            MessagePacket packet = new MessagePacket()
            {
                Message = msg
            };
            client.Send(packet);
        }

        public static void BroadcastMessage<T>(INetworkObject from, INetworkObject to, T data)
        {
            if (WhereAmI != ClientLocation.Remote)
            {
                throw new InvalidOperationException("Can only broadcast as the server!");
            }
            NetworkMessage<T> msg = new NetworkMessage<T>(from, to, WhereAmI == ClientLocation.Remote, data);
            MessagePacket packet = new MessagePacket()
            {
                Message = msg
            };
            NetworkServer.SendToAll(packet);
        }

        public static void Listen<T>(INetworkObject obj, NetworkMessageHandler<T> func)
        {
            if (!ReferenceEquals(obj, func.Target))
            {
                throw new ArgumentException($"{nameof(obj)} is not the same as {nameof(func)}s target.");
            }
            bool result = _networkObjects.TryGetValue(obj, out NetworkObjectData value);
            if (!result)
            {
                Log.Error("Tried to get a NetworkObject that was not registered.");
                return;
            }
            if (value.MessageListeners.ContainsKey(typeof(T)))
            {
                if (value.MessageListeners[typeof(T)].Contains(func))
                {
                    Log.Error($"Function on {func.Target?.GetType().Name ?? "NULL"} with name {func.GetMethodInfo().Name} is already registered.");
                    return;
                }
                value.MessageListeners[typeof(T)].Add(func);
            }
            else
            {
                value.MessageListeners.Add(typeof(T), new List<Delegate>() { func });
            }
        }

        public static void Unlisten<T>(INetworkObject obj, NetworkMessageHandler<T> func)
        {
            if (!ReferenceEquals(obj, func.Target))
            {
                throw new ArgumentException($"{nameof(obj)} is not the same as {nameof(func)}s target.");
            }
            bool result = _networkObjects.TryGetValue(obj, out NetworkObjectData value);
            if (!result)
            {
                Log.Error("Tried to get a NetworkObject that was not registered.");
                return;
            }
            if (value.MessageListeners.ContainsKey(typeof(T)))
            {
                if (!value.MessageListeners[typeof(T)].Contains(func))
                {
                    Log.Error($"Function on {func.Target?.GetType().Name ?? "NULL"} with name {func.GetMethodInfo().Name} is not registered.");
                    return;
                }
                value.MessageListeners[typeof(T)].Remove(func);
            }
            else
            {
                Log.Error("Unable to unregister function which is not registered.");
                return;
            }
        }

        /// <summary>
        /// Tries to find a <see cref="INetworkObject"/> given a type <paramref name="filter"/>. If <paramref name="filter"/> is <see langword="null"/>, will find the first object with that <paramref name="id"/> of any <see cref="Type"/>. If not found, will return a <see langword="default"/> tuple. (Aka a tuple where element 1 and 2 are both <see langword="null"/>).
        /// </summary>
        /// <param name="id"></param>
        /// <param name="filter"></param>
        /// <returns></returns>
        public static (INetworkObject, NetworkObjectData) FindNetworkObject(int id, Type filter)
        {
            if (filter == null)
            {
                return GetNetworkObjectByID(id);
            }
            else
            {
                return GetNetworkObjectsByID(id).Where(x => x.Item1.GetType() == filter).FirstOrDefault();
            }
        }

        /// <summary>
        /// Attempts to find a <see cref="INetworkObject"/> by <see cref="INetworkObject.NetworkID"/>. Will return the first one found.
        /// </summary>
        /// <param name="id"></param>
        /// <returns></returns>
        public static (INetworkObject, NetworkObjectData) GetNetworkObjectByID(int id)
        {
            INetworkObject obj = _networkObjects.Keys.FirstOrDefault(x => x.NetworkID == id);
            if (obj != null)
            {
                return (obj, _networkObjects[obj]);
            }
            return (null, null);
        }

        /// <summary>
        /// Attempts to find all <see cref="INetworkObject"/>s with a specific <paramref name="id"/>.
        /// </summary>
        /// <param name="id"></param>
        /// <returns></returns>
        public static List<(INetworkObject, NetworkObjectData)> GetNetworkObjectsByID(int id)
        {
            return _networkObjects.Where(x => x.Key.NetworkID == id).Select(x => (x.Key, x.Value)).ToList();
        }

        /// <summary>
        /// Prints all <see cref="INetworkObject"/>s from <see cref="_networkObjects"/> using <see cref="Log.Info(string)"/>.
        /// </summary>
        public static void PrintNetworkObjects()
        {
            Log.Info($"PRINT NETWORK OBJECTS!!!");
            List<INetworkObject> objs = _networkObjects.Keys.ToList();
            objs.Sort((x, y) =>
            {
                return x.NetworkID - y.NetworkID;
            });
            foreach (INetworkObject networkObject in objs)
            {
                Log.Info($"Object: {networkObject}, Data: {_networkObjects[networkObject]}");
            }
        }

        private static readonly List<NetworkObjectSpawner> _networkObjectSpawners = new List<NetworkObjectSpawner>();

        /// <summary>
        /// Allows for spawning of an <see cref="INetworkObject"/> controlled via external code. Note that <see cref="ObjectManagePacket"/> will be null if the <see cref="INetworkObject"/> type is the same as <see cref="NetworkServer.ClientAvatar"/>.
        /// </summary>
        /// <param name="packet"></param>
        /// <param name="handle"></param>
        /// <returns></returns>
        public delegate INetworkSpawnable NetworkSpawnerDelegate(ObjectManagePacket packet, NetworkHandle handle);

        /// <summary>
        /// Registers a <see cref="NetworkSpawnerDelegate"/> to a specific <see cref="Type"/>. Duplicates are not allowed. Returns a <see cref="bool"/> representing success.
        /// </summary>
        /// <param name="type"></param>
        /// <param name="spawner"></param>
        /// <param name="allowSubclasses"></param>
        /// <returns></returns>
        public static bool RegisterSpawner(Type type, NetworkSpawnerDelegate spawner, bool allowSubclasses)
        {
            if (_networkObjectSpawners.Any(x => x.TargetType == type))
            {
                Log.Error("Can't register that spawner: The type is already registered.");
                return false;
            }
            NetworkObjectSpawner spawnerStruct = new NetworkObjectSpawner()
            {
                Spawner = spawner,
                AllowSubclasses = allowSubclasses,
                TargetType = type
            };
            _networkObjectSpawners.Add(spawnerStruct);
            Log.Debug($"Registered spawner {spawnerStruct}");
            return true;
        }

        /// <summary>
        /// Unregisters a <see cref="NetworkSpawnerDelegate"/> from a <see cref="Type"/>.
        /// </summary>
        /// <param name="type"></param>
        /// <param name="spawnerDelegate"></param>
        /// <returns></returns>
        public static bool UnregisterSpawner(Type type, NetworkSpawnerDelegate spawnerDelegate)
        {
            NetworkObjectSpawner spawner = _networkObjectSpawners.FirstOrDefault(x => x.TargetType == type && x.Spawner == spawnerDelegate);
            if (spawner == default(NetworkObjectSpawner))
            {
                Log.Error("Can't unregister that spawner: Not Found");
                return false;
            }
            _networkObjectSpawners.Remove(spawner);
            return true;
        }

        /// <summary>
        /// Attempts to find the best possible <see cref="NetworkSpawnerDelegate"/> for a <see cref="Type"/>. This is done by trying to find the class that is the most closest to it within the inheritance hierarchy. If <see cref="NetworkObjectSpawner.AllowSubclasses"/> is <see langword="false"/>, this method will attempt to find the spawner that matches exactly. Returns <see langword="null"/> if no spawner is found.
        /// </summary>
        /// <param name="type"></param>
        /// <returns></returns>
        public static NetworkObjectSpawner GetBestSpawner(Type type)
        {
            NetworkObjectSpawner objSpawner = null;
            int bestApproxObj = int.MaxValue;
            foreach (NetworkObjectSpawner possibleSpawner in _networkObjectSpawners)
            {
                if (possibleSpawner.AllowSubclasses)
                {
                    int distance = type.HowManyClassesUp(possibleSpawner.TargetType);
                    Log.Debug($"{possibleSpawner.TargetType} is {distance} classes away from {type}");
                    if (distance == -1)
                    {
                        continue;
                    }
                    if (distance < bestApproxObj)
                    {
                        bestApproxObj = distance;
                        objSpawner = possibleSpawner;
                    }
                }
                else
                {
                    if (possibleSpawner.TargetType != type)
                    {
                        continue;
                    }
                    objSpawner = possibleSpawner;
                    break;
                }
            }
            return objSpawner;
        }

        internal static void ModifyNetworkObjectLocal(ObjectManagePacket packet, NetworkHandle handle)
        {
            //Spawning
            //prevent clients from spawning in whatever they want.
            if (packet.Action == ObjectManagePacket.ObjectManageAction.Create && WhereAmI == ClientLocation.Local)
            {
                Type objType = packet.ObjectType ?? throw new NullReferenceException("Cannot find type by name or assembly.");
                List<(INetworkObject, NetworkObjectData)> existingObjects = GetNetworkObjectsByID(packet.NewNetworkID);
                foreach ((INetworkObject, NetworkObjectData) obj in existingObjects)
                {
                    if (obj.Item1 != null && obj.Item1.Spawnable)
                    {
                        if (obj.Item1.GetType() != objType)
                        {
                            obj.Item1.LocalDestroy();
                        }
                        else
                        {
                            ObjectManagePacket alreadyExistsPacket = new ObjectManagePacket()
                            {
                                Action = ObjectManagePacket.ObjectManageAction.AlreadyExists,
                                ObjectType = objType,
                                NewNetworkID = packet.NewNetworkID,
                                NetworkIDTarget = packet.NetworkIDTarget,
                            };
                            handle.Client.Send(alreadyExistsPacket);
                            Log.Warning($"We already have '{obj.Item1}' on NetID {packet.NewNetworkID}, sending a already exists response.");
                            return;
                        }
                    }
                }

                Log.Debug($"Spawning a new instance of {objType}");
                NetworkObjectSpawner objSpawner = GetBestSpawner(objType);
                INetworkObject netObj;
                if (objSpawner == null)
                {
                    Log.Debug($"No spawner found for type {objType}, using Activator.");
                    netObj = (INetworkObject)Activator.CreateInstance(objType);
                }
                else
                {
                    Log.Debug($"Best spawner select for type {objType}.");
                    netObj = (INetworkObject)objSpawner.Spawner.Invoke(packet, handle);
                }
                if (netObj == null)
                {
                    throw new NullReferenceException($"Failed to spawn {objType.FullName}");
                }
                Log.Debug($"Object created: {netObj}");
                netObj.NetworkID = packet.NewNetworkID;
                netObj.OwnerClientID = packet.OwnerID;
                netObj.OwnershipMode = packet.OwnershipMode;
                netObj.Active = packet.Active;
                ObjectManagePacket creationConfirmation = new ObjectManagePacket()
                {
                    NetworkIDTarget = netObj.NetworkID,
                    NewNetworkID = netObj.NetworkID,
                    Action = ObjectManagePacket.ObjectManageAction.ConfirmCreate,
                };
                handle.Client.Send(creationConfirmation);
                AddNetworkObject(netObj);
                netObj.ReceiveExtraData(packet.ExtraData);
                netObj.OnLocalSpawned(packet);
                if (netObj.OwnerClientID == handle.Client.ClientID)
                {
                    netObj.OnOwnerLocalSpawned(handle.Client);
                }
                return;
            }

            foreach (INetworkObject @object in _networkObjects.Keys.Where(x => x.NetworkID == packet.NetworkIDTarget))
            {
                //Security
                if (packet.Action != ObjectManagePacket.ObjectManageAction.Create && packet.Action != ObjectManagePacket.ObjectManageAction.ConfirmCreate && packet.Action != ObjectManagePacket.ObjectManageAction.ConfirmDestroy && packet.Action != ObjectManagePacket.ObjectManageAction.AlreadyExists)
                {
                    if (WhereAmI == ClientLocation.Remote)
                    {
                        if (@object.OwnershipMode == OwnershipMode.Client && handle.Client.ClientID != @object.OwnerClientID)
                        {
                            throw new SecurityException($"Attempted to modify an object you do not have permission over. Action: {packet.Action}");
                        }
                        if (@object.OwnershipMode == OwnershipMode.Public && !@object.AllowPublicModification)
                        {
                            throw new SecurityException($"Attempted to modify a public object which is not accepting public modification. Action: {packet.Action}");
                        }
                        if (@object.OwnershipMode == OwnershipMode.Server)
                        {
                            throw new SecurityException($"Attempted to modify a server controlled object. Action: {packet.Action}");
                        }
                    }
                }
                switch (packet.Action)
                {
                    //Unused
                    case ObjectManagePacket.ObjectManageAction.Create:
                        throw new InvalidOperationException("Creation in modification loop (Internal Error)");
                    case ObjectManagePacket.ObjectManageAction.ConfirmCreate:
                        if (WhereAmI == ClientLocation.Local)
                        {
                            throw new InvalidOperationException("Clients should not be creating objects.");
                        }
                        @object.OnNetworkSpawned(handle.Client);
                        if (@object.OwnerClientID == handle.Client.ClientID)
                        {
                            @object.OnOwnerNetworkSpawned(handle.Client);
                        }
                        SendCreatedPulse(handle.Client, @object);
                        @object.SyncVars(handle.Client);
                        break;
                    case ObjectManagePacket.ObjectManageAction.AlreadyExists:
                        //this is fine, just ignore it! - Still log it.
                        if (WhereAmI == ClientLocation.Remote)
                        {
                            Log.Warning($"Seems that client {handle.ClientID} already had '{@object}' spawned. Good for them. Try to avoid sending unneeded spawn packets.");
                        }
                        break;
                    case ObjectManagePacket.ObjectManageAction.Destroy:
                        INetworkObject destructionTarget = @object;
                        if (destructionTarget == default(INetworkObject))
                        {
                            throw new NullReferenceException($"Can't find the object that should be destroyed. ID: {packet.NetworkIDTarget}");
                        }
                        SendDestroyedPulse(handle.Client, destructionTarget);
                        RemoveNetworkObject(destructionTarget);
                        destructionTarget.OnClientDestroy(handle.Client);
                        ObjectManagePacket destroyConfirmPacket = new ObjectManagePacket()
                        {
                            NetworkIDTarget = destructionTarget.NetworkID,
                            NewNetworkID = destructionTarget.NetworkID,
                            Action = ObjectManagePacket.ObjectManageAction.ConfirmDestroy,
                        };
                        handle.Client.Send(destroyConfirmPacket);
                        destructionTarget.Destroy();
                        break;
                    case ObjectManagePacket.ObjectManageAction.ConfirmDestroy:
                        SendDestroyedPulse(handle.Client, null);
                        //Already should have destroyed the object.
                        break;
                    case ObjectManagePacket.ObjectManageAction.Modify:
                        INetworkObject modificationTarget = @object;
                        if (modificationTarget == default(INetworkObject))
                        {
                            throw new NullReferenceException($"Can't find the object to modify. ID: {packet.NetworkIDTarget}");
                        }
                        modificationTarget.OnModify(packet, handle.Client);
                        modificationTarget.NetworkID = packet.NewNetworkID;
                        modificationTarget.OwnerClientID = packet.OwnerID;
                        modificationTarget.PrivilegedIDs = packet.PrivilegedIDs;
                        modificationTarget.ObjectVisibilityMode = packet.ObjectVisibilityMode;
                        modificationTarget.OwnershipMode = packet.OwnershipMode;
                        modificationTarget.Active = packet.Active;
                        modificationTarget.OnModified(handle.Client);
                        SendModifiedPulse(handle.Client, modificationTarget);
                        break;
                    case ObjectManagePacket.ObjectManageAction.ConfirmModify:
                        INetworkObject modificationConfirmTarget = @object;
                        if (modificationConfirmTarget == default(INetworkObject))
                        {
                            throw new NullReferenceException($"Can't find the object to modify. ID: {packet.NetworkIDTarget}");
                        }
                        modificationConfirmTarget.OnModified(handle.Client);
                        SendModifiedPulse(handle.Client, modificationConfirmTarget);
                        break;
                }
                //replicate!
                if (NetworkManager.WhereAmI == ClientLocation.Remote && packet.Action != ObjectManagePacket.ObjectManageAction.ConfirmCreate && packet.Action != ObjectManagePacket.ObjectManageAction.ConfirmDestroy && packet.Action != ObjectManagePacket.ObjectManageAction.ConfirmModify && packet.Action != ObjectManagePacket.ObjectManageAction.Create)
                {
                    NetworkServer.SendToAll(packet, x => x.ClientID != handle.Client.ClientID);
                }
            }
        }

        #region Pulse

        public static void SendModifiedPulse(NetworkClient client, INetworkObject modifiedObject)
        {
            foreach (INetworkObject networkObject in _networkObjects.Keys)
            {
                networkObject.OnModified(modifiedObject, client);
            }
        }

        public static void SendCreatedPulse(NetworkClient client, INetworkObject createdObject)
        {
            foreach (INetworkObject networkObject in _networkObjects.Keys)
            {
                networkObject.OnCreated(createdObject, client);
            }
        }

        public static void SendDestroyedPulse(NetworkClient client, INetworkObject destroyedObject)
        {
            foreach (INetworkObject networkObject in _networkObjects.Keys)
            {
                networkObject.OnDestroyed(destroyedObject, client);
            }
        }

        public static void SendReadyPulse(NetworkClient sender, bool isReady)
        {
            foreach (INetworkObject @object in _networkObjects.Keys)
            {
                @object.OnReady(sender, isReady);
            }
        }

        public static void SendAddedPulse(INetworkObject addedObject)
        {
            foreach (INetworkObject networkObject in _networkObjects.Keys.Where(x => x.NetworkID == addedObject.NetworkID))
            {
                networkObject.OnAdded(addedObject);
            }
        }

        public static void SendRemovedPulse(INetworkObject removedObject)
        {
            foreach (INetworkObject networkObject in _networkObjects.Keys.Where(x => x.NetworkID == removedObject.NetworkID))
            {
                networkObject.OnRemoved(removedObject);
            }
        }

        public static void SendDisconnectedPulse(NetworkClient networkClient)
        {
            foreach (INetworkObject @object in _networkObjects.Keys)
            {
                @object.OnDisconnected(networkClient);
                if (@object.OwnerClientID == networkClient.ClientID)
                {
                    @object.OnOwnerDisconnected(networkClient);
                }
            }
        }

        public static void SendConnectedPulse(NetworkClient client)
        {
            foreach (INetworkObject @object in _networkObjects.Keys)
            {
                @object.OnConnected(client);
            }
        }

        #endregion

        /// <summary>
        /// Returns the next available unused NetworkID
        /// </summary>
        /// <returns>
        /// A Network ID which hasn't been used before.
        /// </returns>
        public static int GetNextNetworkObjectID()
        {
            List<int> ids = _networkObjects.Keys.Select(x => x.NetworkID).ToList();
            if (ids.Count == 0)
            {
                return 1;
            }
            int id = ids.GetFirstEmptySlot();
            return id;
        }

        #region Network Object Get/Set/Remove

        private static readonly object _networkObjectLock = new object();

        /// <summary>
        /// Determines if the given <see cref="INetworkObject"/> is registered.
        /// </summary>
        /// <param name="networkObject">
        /// The <see cref="INetworkObject"/> to check for.
        /// </param>
        /// <returns>
        /// <see cref="true"/> if network object is registered, <see cref="false"/> if it isn't.
        /// </returns>
        public static bool IsRegistered(INetworkObject networkObject)
        {
            return _networkObjects.ContainsKey(networkObject);
        }

        /// <summary>
        /// Returns all registered <see cref="INetworkObject"/s.
        /// </summary>
        /// <returns></returns>
        public static List<INetworkObject> GetNetworkObjects()
        {
            return _networkObjects.Keys.ToList();
        }

        /// <summary>
        /// Adds a <see cref="INetworkObject"/> to the list of objects. This will ensure a <see cref="INetworkObject.NetworkID"/> is given, as well as call <see cref="INetworkObject.OnAdded(INetworkObject)"/>, as well as try to find all <see cref="NetworkSyncVar{T}"/> on the object and cache them (if they are not cached already). This will also check and scan for methods with the <see cref="NetworkInvokable"/> and <see cref="PacketListener"/> attribute.
        /// </summary>
        /// <param name="networkObject">
        /// An instance of the a class which implements the <see cref="INetworkObject"/> interface
        /// </param>
        /// <returns>
        /// A <see cref="bool"/> which shows if the method succeeded or not. 
        /// </returns>
        public static bool AddNetworkObject(INetworkObject networkObject)
        {
            lock (_networkObjectLock)
            {
                if (networkObject.NetworkID == 0)
                {
                    networkObject.EnsureNetworkIDIsGiven();
                }
                if (_networkObjects.ContainsKey(networkObject))
                {
                    Log.Error("Tried to add network object that already exists.");
                    return false;
                }
                else
                {
                    networkObject.OnBeforeRegister();
                    NetworkObjectData data = GetNetworkObjectData(networkObject);
                    bool added = _networkObjects.TryAdd(networkObject, data);
                    if (added)
                    {
                        SendAddedPulse(networkObject);
                        networkObject.OnAfterRegister();
                    }
                    else
                    {
                        Log.Error($"Failed to add {networkObject}!");
                    }
                    return added;
                }
            }
        }

        /// <summary>
        /// Adds the <see cref="INetworkObject"/> if it does not exist.
        /// </summary>
        /// <param name="networkObject"></param>
        public static void AddNetworkObjectIfNotExists(INetworkObject networkObject)
        {
            if (GetNetworkObjectByID(networkObject.NetworkID) == (null, null))
            {
                AddNetworkObject(networkObject);
            }
        }

        /// <summary>
        /// Forces the library to re-check the type of the <paramref name="networkObject"/> before changing out its reference.
        /// </summary>
        /// <param name="networkObject"></param>
        /// <returns></returns>
        public static bool ModifyNetworkID(INetworkObject networkObject)
        {
            if (networkObject.NetworkID == 0)
            {
                Log.Error($"Network Object {networkObject.GetType().Name} was ignored because NetworkID 0 is reserved. Please choose another ID.");
                return false;
            }
            if (!_networkObjects.ContainsKey(networkObject))
            {
                Log.Warning("Tried to modify network object that does not exist.");
                return false;
            }
            else
            {
                NetworkObjectData data = GetNetworkObjectData(networkObject);
                _networkObjects[networkObject] = data;
                return true;
            }
        }

        /// <summary>
        /// Removes a <see cref="INetworkObject"/> from the list of registered objects.
        /// </summary>
        /// <param name="networkObject">
        /// The <see cref="INetworkObject"/> to remove.
        /// </param>
        /// <returns>
        /// A <see cref="bool"/> which shows if the method succeeded or not. 
        /// </returns>
        public static bool RemoveNetworkObject(INetworkObject networkObject)
        {
            lock (_networkObjectLock)
            {
                bool removed = _networkObjects.TryRemove(networkObject, out NetworkObjectData _);
                if (removed)
                {
                    SendRemovedPulse(networkObject);
                }
                else
                {
                    Log.Error($"Failed to remove {networkObject}! Does it exist?");
                }
                return removed;
            }
        }

        /// <summary>
        /// Removes any <see cref="INetworkObject"/> which match the ID.
        /// </summary>
        /// <param name="id"></param>
        /// <returns>
        /// How many objects are removed.
        /// </returns>
        [Obsolete("This method does the same thing unless you have duplicate IDs.")]
        public static int RemoveAllNetworkObjectsByID(int id)
        {
            if (id == 0)
            {
                Log.Warning("Trying to remove all objects with NetID 0, are you sure you know what you are doing?");
            }
            List<INetworkObject> networkObjects = _networkObjects.Keys.Where(x => x.NetworkID == id).ToList();
            int removed = 0;
            foreach (INetworkObject netObj in networkObjects)
            {
                if (RemoveNetworkObject(netObj))
                {
                    removed++;
                }
            }
            return removed;
        }

        /// <summary>
        /// Will parse a <see cref="Type"/> and convert a cache (<see cref="NetworkObjectData"/>) of all fields, methods, and other important attributes to speed up reflection.
        /// </summary>
        /// <param name="t"></param>
        /// <returns></returns>
        public static NetworkObjectData GetNetworkObjectData(Type t)
        {
            if (_preCache.Any(x => x.TargetObject == t) || TypeToTypeWrapper.ContainsValue(t))
            {
                return _preCache.FirstOrDefault(x => x.TargetObject == t);
            }
            Log.Debug($"Type {t.Name} has never been seen before, registering.");
            Type baseType = t.BaseType;
            if (t.GetInterfaces().Contains(typeof(ITypeWrapper)))
            {
                if (t.ContainsGenericParameters)
                {
                    Log.Warning($"Type: {t.Name} cannot be imported as a Type Wrapper because it contains generic parameters. Implement a type which does not contain generics by making a subclass, or remove the generics.");
                }
                else
                {
                    object obj = Activator.CreateInstance(t);
                    MethodInfo method = obj.GetType().GetMethod(nameof(ITypeWrapper.GetContainedType));
                    Type targetType = (Type)method.Invoke(obj, null);
                    if (!TypeToTypeWrapper.ContainsKey(targetType))
                    {
                        TypeToTypeWrapper.Add(targetType, t);
                    }
                    Log.Debug($"Wrapper {obj.GetType().Name} maps to type {targetType.Name}");
                }
            }
            NetworkObjectData networkObjectCache = new NetworkObjectData
            {
                TargetObject = t,
                Invocables = new Dictionary<MethodInfo, NetworkInvokable>(),
                MethodToIndex = new Dictionary<MethodInfo, int>(),
                IndexToMethod = new Dictionary<int, MethodInfo>(),
                MessageListeners = new Dictionary<Type, List<Delegate>>()
            };
            int counter = 0;
            networkObjectCache.Listeners = new Dictionary<Type, List<PacketListenerData>>();
            networkObjectCache.SyncVars = new List<FieldInfo>();
            List<MethodInfo> methods = t.GetMethodsDeep(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).ToList();
            methods.Sort((x, y) =>
            {
                return x.Name.CompareTo(y.Name);
            });
            foreach (MethodInfo method in methods)
            {
                if (method.GetCustomAttribute<PacketListener>() != null)
                {
                    if (method.GetParameters().Length < AcceptedMethodArguments.Length)
                    {
                        Log.Warning("Method " + method.Name + " was ignored because it doesn't have the proper amount of arguments");
                    }
                    else
                    {
                        bool methodArgsFailed = false;
                        for (int i = 0; i < AcceptedMethodArguments.Length; i++)
                        {
                            Type methodType = method.GetParameters()[i].ParameterType;
                            Type acceptedType = AcceptedMethodArguments[i];
                            if (!methodType.IsSubclassDeep(acceptedType))
                            {
                                Log.Warning($"Method {method.Name} doesn't accept the correct parameters, it has been ignored. Note that the correct parameters are: {string.Join(",", AcceptedMethodArguments.Select(x => x.Name))}");
                                methodArgsFailed = true;
                            }
                        }
                        if (!methodArgsFailed)
                        {
                            PacketListener attribute = method.GetCustomAttribute<PacketListener>();
                            PacketListenerData data = new PacketListenerData
                            {
                                Attribute = attribute,
                                AttachedMethod = method
                            };
                            if (!networkObjectCache.Listeners.ContainsKey(attribute.DefinedType))
                            {
                                networkObjectCache.Listeners.Add(attribute.DefinedType, new List<PacketListenerData>() { data });
                            }
                            else
                            {
                                if (!networkObjectCache.Listeners[attribute.DefinedType].Contains(data))
                                {
                                    networkObjectCache.Listeners[attribute.DefinedType].Add(data);
                                }
                            }
                        }
                    }
                }

                if (method.GetCustomAttribute<NetworkInvokable>() != null)
                {
                    if (networkObjectCache.Invocables.ContainsKey(method))
                    {
                        Log.Warning($"Tried to cache duplicate! Type: {t.FullName}, Method: {method.Name}");
                        continue;
                    }
                    networkObjectCache.Invocables.Add(method, method.GetCustomAttribute<NetworkInvokable>());
                    networkObjectCache.MethodToIndex.Add(method, counter);
                    networkObjectCache.IndexToMethod.Add(counter, method);
                    counter++;
                }
            }
            List<FieldInfo> syncVars = new List<FieldInfo>();
            FieldInfo[] fields = t.GetAllFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (FieldInfo field in fields)
            {
                if (!field.FieldType.GetInterfaces().Contains(typeof(INetworkSyncVar)))
                {
                    continue;
                }
                syncVars.Add(field);
            }
            networkObjectCache.SyncVars = syncVars;
            Log.Debug($"Type {t.Name} has the following network object information: {networkObjectCache}");
            return networkObjectCache;
        }

        /// <summary>
        ///  Creates or finds a <see cref="NetworkObjectData"/> instance.
        /// </summary>
        /// <param name="target"></param>
        /// <returns></returns>
        public static NetworkObjectData GetNetworkObjectData(INetworkObject target)
        {
            Type typeOfObject = target.GetType();
            NetworkObjectData data = GetNetworkObjectData(typeOfObject);
            foreach (FieldInfo field in data.SyncVars)
            {
                INetworkSyncVar var;
                if (field.GetValue(target) == null)
                {
                    Log.Warning($"Field '{field.Name}' on '{target}' is returning null, creating one dynamically. (Not good, try to use OnBeforeRegister()!)");
                    var = (INetworkSyncVar)Activator.CreateInstance(field.FieldType, target, target.OwnershipMode);
                }
                else
                {
                    var = (INetworkSyncVar)field.GetValue(target);
                }
                if (var.OwnerObject == default)
                {
                    var.OwnerObject = target;
                }
                if (var.Name == string.Empty)
                {
                    Log.Warning($"Field '{field.Name}' on '{target}' is not named correctly. Have you considered naming it before object registration? This can be ignored if you don't care to do this.");
                    var.Name = field.Name;
                }
                field.SetValue(target, var);
            }
            return data;
        }
        #endregion

        #endregion

        #region Packet Listeners

        /// <summary>
        /// Updates all packet listeners.
        /// </summary>
        /// <param name="header">
        /// The <see cref="PacketHeader"/> of the packet you wish to trigger a send of.
        /// </param>
        /// <param name="data">
        /// A <see cref="byte[]"/> of the data of that packet. Note that it is the full data, do not trim out the header.
        /// </param>
        /// <param name="runningClient">
        /// A reference to a <see cref="NetworkClient"/> which ran this method.
        /// </param>
        public static void TriggerPacketListeners(PacketHeader header, byte[] data, NetworkClient runningClient)
        {
            ClientLocation clientLocation = runningClient.CurrentClientLocation;
            if (header.Type != PacketType.Custom)
            {
                Log.Error("Non Custom packets cannot be used in PacketListeners");
                return;
            }
            CustomPacket cPacket = new CustomPacket();
            cPacket.Deserialize(data);
            if (!AdditionalPacketTypes.TryGetValue(cPacket.CustomPacketID, out Type packetType))
            {
                Log.Error("Unknown Custom packet. ID: " + cPacket.CustomPacketID);
                return;
            }
            //Log.Debug(packetType.Name);
            Packet packet = (Packet)Activator.CreateInstance(packetType);
            ByteReader reader = packet.Deserialize(data);
            //if (reader.ReadBytes < header.Size)
            //{
            //    Log.Warning($"Packet with ID {cPacket.CustomPacketID} was not fully consumed, the header specified a length which was greater then what was read. Actual: {reader.ReadBytes}, Header: {header.Size}");
            //}
            object changedPacket = Convert.ChangeType(packet, packetType);
            NetworkHandle handle = new NetworkHandle(runningClient, (Packet)changedPacket);
            if (cPacket.NetworkIDTarget == 0)
            {
                //Log.Debug("Handle Client-Client communication!");
                MethodInfo[] clientMethods = runningClient.GetType().GetMethods().ToArray();
                foreach (MethodInfo method in clientMethods)
                {
                    PacketListener listener = method.GetCustomAttribute<PacketListener>();
                    if (listener == null)
                    {
                        continue;
                    }
                    NetworkDirection packetDirection = listener.DefinedDirection;
                    Type listenerType = listener.DefinedType;
                    if (packetType != listenerType)
                    {
                        continue;
                    }
                    object[] allParams = { changedPacket, runningClient, handle };
                    object[] methodArgs = method.MatchParameters(allParams.ToList()).ToArray();
                    if (packetDirection == NetworkDirection.Any)
                    {
                        method.Invoke(runningClient, methodArgs);
                        continue;
                    }
                    if (packetDirection == NetworkDirection.Client && clientLocation == ClientLocation.Remote)
                    {
                        method.Invoke(runningClient, methodArgs);
                        continue;
                    }
                    if (packetDirection == NetworkDirection.Server && clientLocation == ClientLocation.Local)
                    {
                        method.Invoke(runningClient, methodArgs);
                        continue;
                    }
                }
                return;
            }
            List<INetworkObject> objects = _networkObjects.Keys.Where(x => x.NetworkID == cPacket.NetworkIDTarget && x.Active).ToList();
            if (objects.Count == 0)
            {
                Log.Warning($"Target NetworkID revealed no active objects registered! ID: {cPacket.NetworkIDTarget}");
                return;
            }
            //This may look not very efficient, but you aren't checking EVERY possible object, only the ones which match the TargetID.
            //The other way I could do this is by making a nested dictionary hell hole, but I don't want to do that.
            foreach (INetworkObject netObj in objects)
            {
                if (!_networkObjects[netObj].Listeners.ContainsKey(packetType) && objects.Count == 1)
                {
                    Log.Warning($"Can't find any listeners for packet type: {packetType.Name} in object type: {netObj.GetType().Name}, it is also the only object for this NetworkID that is enabled.");
                    return;
                }
                else if (!_networkObjects[netObj].Listeners.ContainsKey(packetType) && objects.Count > 1)
                {
                    continue;
                }
                List<PacketListenerData> packetListeners = _networkObjects[netObj].Listeners[packetType];
                //Log.Debug($"Packet listeners for type {netObj.GetType().Name}: {packetListeners.Count}");
                foreach (PacketListenerData packetListener in packetListeners)
                {
                    if (packetListener.Attribute.DefinedDirection == NetworkDirection.Any)
                    {
                        packetListener.AttachedMethod.Invoke(netObj, new object[] { changedPacket, runningClient });
                        continue;
                    }
                    if (packetListener.Attribute.DefinedDirection == NetworkDirection.Client && clientLocation == ClientLocation.Remote)
                    {
                        packetListener.AttachedMethod.Invoke(netObj, new object[] { changedPacket, runningClient });
                        continue;
                    }
                    if (packetListener.Attribute.DefinedDirection == NetworkDirection.Server && clientLocation == ClientLocation.Local)
                    {
                        packetListener.AttachedMethod.Invoke(netObj, new object[] { changedPacket, runningClient });
                        continue;
                    }
                }
            }
        }

        #endregion

        #region Sync Vars

        //being called externally
        internal static void UpdateSyncVarsInternal(SyncVarUpdatePacket packet, NetworkClient runner)
        {
            List<SyncVarData> publicReplicated = new List<SyncVarData>();
            foreach (SyncVarData data in packet.Data)
            {
                List<INetworkObject> objs = _networkObjects.Keys.Where(x => x.NetworkID == data.NetworkIDTarget).ToList();
                foreach (INetworkObject obj in objs)
                {
                    NetworkObjectData networkObjectData = _networkObjects[obj];
                    FieldInfo field = networkObjectData.SyncVars.FirstOrDefault(x => x.Name == data.TargetVar);
                    if (field == default)
                    {
                        if (objs.Count == 1)
                        {
                            Log.Warning($"No such Network Sync Var '{data.TargetVar}' on object type {obj.GetType().FullName}, object: {obj}");
                        }
                        continue;
                    }
                    if (field.GetValue(obj) == null)
                    {
                        Log.Warning($"Network Sync Var '{data.TargetVar}' is null on object {obj}");
                        continue;
                    }
                    INetworkSyncVar syncVar = field.GetValue(obj) as INetworkSyncVar;
                    if (syncVar == default)
                    {
                        Log.Warning($"Network Sync Var '{data.TargetVar}' on object {obj.GetType().FullName} is not an actual sync var, but is listed as one. Object: {obj}");
                        continue;
                    }
                    if (syncVar.OwnershipMode != OwnershipMode.Public)
                    {
                        if (syncVar.OwnershipMode == OwnershipMode.Client && WhereAmI == ClientLocation.Remote)
                        {
                            if (runner.ClientID != syncVar.OwnerObject.OwnerClientID && !syncVar.OwnerObject.HasPrivilege(runner.ClientID))
                            {
                                continue;
                            }
                        }
                    }
                    if (syncVar.OwnershipMode == OwnershipMode.Server && WhereAmI == ClientLocation.Remote)
                    {
                        continue;
                    }
                    object value = ByteConvert.Deserialize(data.Data, out int read);
                    //Log.Debug($"Set {syncVar.Name} to {value} on {syncVar.OwnerObject}");
                    syncVar.RawSet(value, runner);
                    syncVar.RawSet(data.Mode, runner);
                    syncVar.OwnerObject.OnSyncVarChanged(runner, syncVar);
                    if (WhereAmI == ClientLocation.Remote && syncVar.OwnerObject.ObjectVisibilityMode != ObjectVisibilityMode.OwnerAndServer)
                    {
                        if (!publicReplicated.Any(x => x.NetworkIDTarget == data.NetworkIDTarget && x.TargetVar == data.TargetVar))
                        {
                            publicReplicated.Add(data);
                        }
                    }
                }
                foreach (INetworkObject obj in _networkObjects.Keys.Where(x => x.NetworkID == data.NetworkIDTarget))
                {
                    obj.OnSyncVarsChanged();
                }
            }
            if (WhereAmI == ClientLocation.Remote)
            {
                SyncVarUpdatePacket replicatePacket = new SyncVarUpdatePacket()
                {
                    Data = publicReplicated,
                };
                NetworkServer.SendToAll(replicatePacket);
            }
        }

        #endregion

        #region Network Invoke

        private readonly static List<int> _networkInvocations = new List<int>();

        private readonly static List<NetworkInvokationResultPacket> _networkInvocationResults = new List<NetworkInvokationResultPacket>();

        public static event Action<NetworkInvokationResultPacket> OnNetworkInvocationResult;

        /// <summary>
        /// Determines if a certain callback is ready to be handled yet. 
        /// </summary>
        /// <param name="callBack"></param>
        /// <param name="packet"></param>
        /// <returns></returns>
        public static bool IsReady(int callBack, out NetworkInvokationResultPacket packet)
        {
            if (_networkInvocationResults.Where(x => x.CallbackID == callBack).Any())
            {
                packet = null;
                return false;
            }
            else
            {
                packet = _networkInvocationResults.Where(x => x.CallbackID == callBack).FirstOrDefault();
                return true;
            }
        }

        /// <summary>
        /// Consumes a callback.
        /// </summary>
        /// <param name="callback"></param>
        /// <returns></returns>
        public static NetworkInvokationResultPacket ConsumeNetworkInvocationResult(int callback)
        {
            if (!IsReady(callback, out NetworkInvokationResultPacket packet))
            {
                Log.Warning("Attempted to get not ready network invocation result with callback ID: " + callback);
                return null;
            }
            _networkInvocationResults.Remove(packet);
            return packet;
        }

        private static MethodInfo GetNetworkInvokeMethod(MethodInfo[] methods, Type[] arguments, string name)
        {
            string[] expectedArgs = arguments.Select(x => x.FullName).ToArray();
            foreach (MethodInfo curMethod in methods)
            {
                if (curMethod.Name != name)
                {
                    continue;
                }
                List<string> methodArgs = curMethod.GetParameters().Select(y => y.ParameterType.FullName).ToList();
                if (methodArgs.Count == 0 && expectedArgs.Length != 0)
                {
                    continue;
                }
                if (expectedArgs.Length != 0)
                {
                    if (curMethod.GetParameters()[0].ParameterType.IsSubclassDeep(typeof(NetworkClient)) && !arguments[0].IsSubclassDeep(typeof(NetworkClient)))
                    {
                        methodArgs.RemoveAt(0);
                    }
                    else if (curMethod.GetParameters()[0].ParameterType.IsSubclassDeep(typeof(NetworkHandle)) && !arguments[0].IsSubclassDeep(typeof(NetworkHandle)))
                    {
                        methodArgs.RemoveAt(0);
                    }
                }
                else
                {
                    return curMethod;
                }
                if (methodArgs.ToArray().ArraysEqual(expectedArgs))
                {
                    return curMethod;
                }
            }
            Log.Error($"Can't find method {name} with args {string.Join(",", arguments.Select(x => x.Name))}");
            return null;
        }

        internal static void NetworkInvokeInternal(NetworkInvokationResultPacket packet, NetworkClient receiver)
        {
            if (packet.IgnoreResult)
            {
                //return;
            }
            if (!packet.Success)
            {
                Log.Error("Network Invocation failed. Error: " + packet.ErrorMessage);
            }
            _networkInvocationResults.Add(packet);
            OnNetworkInvocationResult?.Invoke(packet);
        }

        internal static object NetworkInvokeInternal(NetworkInvocationPacket packet, NetworkClient Receiver, bool localCall = false)
        {
            Type targetType = packet.TargetType ?? throw new NetworkInvocationException($"Cannot find type: '{packet.TargetType}'.", new NullReferenceException());
            object target = Receiver;
            List<object> targets = new List<object>();
            if (packet.NetworkIDTarget != 0)
            {
                List<INetworkObject> netObjs = _networkObjects.Keys.Where(x => x.NetworkID == packet.NetworkIDTarget && x.GetType() == targetType).ToList();
                if (netObjs.Count != 0)
                {
                    target = netObjs[0];
                    targets.AddRange(netObjs);
                }
            }
            else
            {
                if (targetType.IsSubclassDeep(typeof(NetworkClient)))
                {
                    targets.Add(target);
                }
            }
            if (targets.Count == 0)
            {
                throw new NetworkInvocationException($"Unable to find any {nameof(INetworkObject)}s with ID: " + packet.NetworkIDTarget);
            }
            if (target == null)
            {
                throw new NetworkInvocationException($"Unable to find the Object this packet is referencing.");
            }
            Type[] arguments = packet.Arguments.Select(x => x.Type).ToArray();
            NetworkObjectData objData = GetNetworkObjectData(target.GetType());
            MethodInfo[] methods = null;
            MethodInfo method = null;
#pragma warning disable CS0618 // Type or member is obsolete
            if (packet.MethodName != string.Empty)
            {
                methods = GetNetworkObjectData(target.GetType()).Invocables.Keys.ToArray();
                method = GetNetworkInvokeMethod(methods, arguments, packet.MethodName) ?? throw new NetworkInvocationException($"Cannot find method: '{packet.MethodName}' in type: {targetType.FullName}, Methods: {string.Join("\n", methods.Select(x => x.ToString()))}", new NullReferenceException());
#pragma warning restore CS0618 // Type or member is obsolete
            }
            else
            {
                method = objData.IndexToMethod[packet.MethodIndex];
            }
            NetworkInvokable invokable = method.GetCustomAttribute<NetworkInvokable>();
            if (!localCall)
            {
                if (invokable.Direction == NetworkDirection.Server && Receiver.CurrentClientLocation == ClientLocation.Remote)
                {
                    throw new SecurityException($"Attempted to invoke network method from incorrect direction. Method: {method.Name}");
                }
                if (invokable.Direction == NetworkDirection.Client && Receiver.CurrentClientLocation == ClientLocation.Local)
                {
                    throw new SecurityException($"Attempted to invoke network method from incorrect direction. Method: {method.Name}");
                }
                if (invokable.SecureMode && Receiver.CurrentClientLocation != ClientLocation.Local)
                {
                    if (target is NetworkClient client && client.ClientID != Receiver.ClientID)
                    {
                        throw new SecurityException($"Attempted to invoke network method which the client does not own. {method.Name}");
                    }
                    if (target is INetworkObject owned)
                    {
                        if (owned.OwnershipMode == OwnershipMode.Client && owned.OwnerClientID != Receiver.ClientID && !owned.HasPrivilege(Receiver.ClientID))
                        {
                            throw new SecurityException("Attempted to invoke network method which the client does not own.");
                        }
                        else if (owned.OwnershipMode == OwnershipMode.Server && Receiver.CurrentClientLocation != ClientLocation.Local)
                        {
                            throw new SecurityException("Attempted to invoke network method which the client does not own.");
                        }
                        else if (owned.OwnershipMode == OwnershipMode.Public)
                        {
                            //do nothing, everyone owns this object.
                        }
                    }
                    if (!(target is INetworkObject) && !(target is NetworkClient))
                    {
                        if (!method.GetParameters()[0].ParameterType.IsSubclassDeep(typeof(NetworkClient)))
                        {
                            Log.Warning("Method marked secure on an object takes NetworkClient as its first argument, please replace this with NetworkHandle. Method: " + method.Name);
                        }
                    }
                }
            }
            List<object> args = new List<object>();
            if (method.GetParameters()[0].ParameterType.IsSubclassDeep(typeof(NetworkClient)))
            {
                args.Add(Receiver);
            }
            if (method.GetParameters()[0].ParameterType.IsSubclassDeep(typeof(NetworkHandle)))
            {
                NetworkHandle handle = new NetworkHandle(Receiver, packet);
                args.Add(handle);
            }
            foreach (SerializedData data in packet.Arguments)
            {
                object obj = ByteConvert.Deserialize(data, out int read);
                args.Add(obj);
            }
            object result = null;
            if (!packet.IgnoreResult)
            {
                foreach (object obj in targets)
                {
                    result = method.Invoke(obj, args.ToArray());
                }
            }
            else
            {
                foreach (object obj in targets)
                {
                    method.Invoke(obj, args.ToArray());
                }
            }
            if (invokable.Broadcast && packet.IgnoreResult && WhereAmI == ClientLocation.Remote && !localCall)
            {
                Predicate<NetworkClient> pred = x => x.ClientID != Receiver.ClientID;
                if (!invokable.CallLocal)
                {
                    pred = x => true;
                }
                Delegate @delegate = Delegate.CreateDelegate(targetType, method);
                if (@delegate == null)
                {
#pragma warning disable CS0612 // Type or member is obsolete
                    NetworkServer.NetworkInvokeOnAll(target, method.Name, pred, args.Skip(1));
#pragma warning restore CS0612 // Type or member is obsolete
                }
                else
                {
                    NetworkServer.NetworkInvokeOnAll(@delegate, pred, args.Skip(1));
                }
            }
            if (!localCall)
            {
                _networkInvocations.Remove(packet.NetworkIDTarget);
                NetworkInvokationResultPacket resultPacket = new NetworkInvokationResultPacket
                {
                    CallbackID = packet.CallbackID,
                    Result = ByteConvert.Serialize(result),
                    IgnoreResult = packet.IgnoreResult
                };
                Receiver.Send(resultPacket);
            }
            return result;
        }

        [Obsolete("Use delegate override.")]
        public static NetworkInvocationPacket NetworkInvoke(object target, NetworkClient sender, string methodName, bool ignoreResult = true, params object[] args)
        {
            return NetworkInvoke(target, sender, methodName, args, ignoreResult);
        }

        public static NetworkInvocationPacket NetworkInvoke(NetworkClient client, Delegate @delegate, bool ignoreResult = true, params object[] args)
        {
            return NetworkInvoke(client, @delegate, args, ignoreResult: ignoreResult);
        }

        /// <summary>
        /// Sends a network invocation to the target <see cref="NetworkClient"/> with the target <see cref="object"/> which has to be a <see cref="INetworkObject"/> or a <see cref="NetworkClient"/>.
        /// </summary>
        /// <param name="target">
        /// The target <see cref="object"/>, must be either <see cref="INetworkObject"/> or <see cref="NetworkClient"/>.
        /// </param>
        /// <param name="sender">
        /// The <see cref="NetworkClient"/> sender of the invocation.
        /// </param>
        /// <param name="methodName">
        /// The method name of the object from target argument. Note that the method must be a non-static method. The access modifier does not matter.
        /// </param>
        /// <param name="args">
        /// The arguments that should be provided to the method. Note that these arguments are serialized by <see cref="ByteConvert"/>. Note: if your method has <see cref="NetworkClient"/> as its first argument, you do not have to include it, but you can.
        /// </param>
        /// <exception cref="NetworkInvocationException"></exception>
        /// <exception cref="SecurityException"></exception>
        [Obsolete("Use delegate override.")]
        public static NetworkInvocationPacket NetworkInvoke(object target, NetworkClient sender, string methodName, object[] args, bool ignoreResult = true)
        {
            if (args == null)
            {
                args = Array.Empty<object>();
            }
            if (target == null)
            {
                throw new NetworkInvocationException($"Unable to find the NetworkObject this packet is referencing.", new ArgumentNullException(nameof(target)));
            }
            int targetID = 0;
            if (target is INetworkObject networkObject)
            {
                targetID = networkObject.NetworkID;
                if (!networkObject.Active)
                {
                    throw new InvalidOperationException("Cannot NetworkInvokeOnClient on inactive objects.");
                }
            }
            else if (!(target is NetworkClient client))
            {
                throw new NetworkInvocationException($"Provided type is not allowed. Type: {target.GetType().FullName}", new ArgumentException("Can't cast to NetworkClient."));
            }
            Type[] arguments = args.Select(x => x.GetType()).ToArray();
            MethodInfo[] methods = GetNetworkObjectData(target.GetType()).Invocables.Keys.ToArray();
            NetworkObjectData objData = GetNetworkObjectData(target.GetType());
            MethodInfo method = GetNetworkInvokeMethod(methods, arguments, methodName) ?? throw new NetworkInvocationException($"Cannot find method: '{methodName}' in type: {target.GetType().FullName}, Methods: {string.Join("\n", methods.Select(x => x.ToString()))}", new NullReferenceException());
            NetworkInvokable invokable = method.GetCustomAttribute<NetworkInvokable>();
            int index = objData.MethodToIndex[method];
            if (invokable.Direction == NetworkDirection.Client && sender.CurrentClientLocation == ClientLocation.Remote)
            {
                throw new SecurityException($"Attempted to invoke network method from incorrect direction. Method: {method.Name}");
            }
            if (invokable.Direction == NetworkDirection.Server && sender.CurrentClientLocation == ClientLocation.Local)
            {
                throw new SecurityException($"Attempted to invoke network method from incorrect direction. Method: {method.Name}");
            }
            if (invokable.SecureMode && WhereAmI != ClientLocation.Remote)
            {
                if (target is NetworkClient client && client.ClientID != sender.ClientID)
                {
                    throw new SecurityException("Attempted to invoke network method which the client does not own.");
                }
                if (target is INetworkObject owned)
                {
                    if (owned.OwnershipMode == OwnershipMode.Client && owned.OwnerClientID != sender.ClientID && !owned.HasPrivilege(sender.ClientID))
                    {
                        throw new SecurityException("Attempted to invoke network method which the client does not own.");
                    }
                    else if (owned.OwnershipMode == OwnershipMode.Server && sender.CurrentClientLocation != ClientLocation.Remote)
                    {
                        throw new SecurityException("Attempted to invoke network method which the client does not own.");
                    }
                    else if (owned.OwnershipMode == OwnershipMode.Public)
                    {
                        //do nothing, everyone owns this object.
                    }
                }
                if (!(target is INetworkObject) && !(target is NetworkClient))
                {
                    if (method.GetParameters()[0].ParameterType.IsSubclassDeep(typeof(NetworkClient)))
                    {
                        Log.Warning("Method marked secure takes a NetworkClient as the first argument, please replace this with NetworkHandle. Method: " + methodName);
                    }
                }
            }
            NetworkInvocationPacket packet = new NetworkInvocationPacket
            {
                NetworkIDTarget = targetID,
                MethodName = methodName,
                MethodIndex = index
            };
            foreach (object arg in args)
            {
                SerializedData data = ByteConvert.Serialize(arg);
                packet.Arguments.Add(data);
            }
            packet.TargetType = target.GetType();
            int callbackID = _networkInvocations.GetFirstEmptySlot();
            _networkInvocations.Add(callbackID);
            packet.CallbackID = callbackID;
            packet.IgnoreResult = ignoreResult;
            if (invokable.Priority)
            {
                packet.Flags |= PacketFlags.Priority;
            }
            else
            {
                packet.Flags &= ~PacketFlags.Priority;
            }
            if (invokable.KeepOrdered)
            {
                packet.Flags |= PacketFlags.KeepInOrder;
            }
            else
            {
                packet.Flags &= ~PacketFlags.KeepInOrder;
            }
            if (ignoreResult && invokable.Broadcast && NetworkManager.WhereAmI == ClientLocation.Remote)
            {
                NetworkServer.NetworkInvokeOnAll(target, methodName, args);
            }
            else
            {
                sender.Send(packet);
            }
            if (invokable.CallLocal)
            {
                NetworkInvokeInternal(packet, sender, true);
            }
            return packet;
        }

        public static NetworkInvocationPacket NetworkInvoke(NetworkClient sender, Delegate methodTarget, object[] args, bool ignoreResult = true)
        {
            if (args == null)
            {
                args = Array.Empty<object>();
            }
            object target = methodTarget.Target ?? throw new NetworkInvocationException($"Unable to find the NetworkObject this call is referencing.", new ArgumentNullException(nameof(methodTarget)));
            int targetID = 0;
            if (target is INetworkObject networkObject)
            {
                targetID = networkObject.NetworkID;
                if (!networkObject.Active)
                {
                    throw new InvalidOperationException("Cannot NetworkInvokeOnClient on inactive objects.");
                }
            }
            else if (!(target is NetworkClient client))
            {
                throw new NetworkInvocationException($"Provided type is not allowed. Type: {target.GetType().FullName}", new ArgumentException("Can't cast to NetworkClient."));
            }
            Type[] arguments = args.Select(x => x.GetType()).ToArray();
            NetworkObjectData objData = GetNetworkObjectData(target.GetType());
            MethodInfo method = methodTarget.Method;
            int index = objData.MethodToIndex[method];
            NetworkInvokable invokable = method.GetCustomAttribute<NetworkInvokable>();
            if (invokable.Direction == NetworkDirection.Client && sender.CurrentClientLocation == ClientLocation.Remote)
            {
                throw new SecurityException($"Attempted to invoke network method from incorrect direction. Method: {method.Name}");
            }
            if (invokable.Direction == NetworkDirection.Server && sender.CurrentClientLocation == ClientLocation.Local)
            {
                throw new SecurityException($"Attempted to invoke network method from incorrect direction. Method: {method.Name}");
            }
            if (invokable.SecureMode && WhereAmI != ClientLocation.Remote)
            {
                if (target is NetworkClient client && client.ClientID != sender.ClientID)
                {
                    throw new SecurityException("Attempted to invoke network method which the client does not own.");
                }
                if (target is INetworkObject owned)
                {
                    if (owned.OwnershipMode == OwnershipMode.Client && owned.OwnerClientID != sender.ClientID && !owned.HasPrivilege(sender.ClientID))
                    {
                        throw new SecurityException("Attempted to invoke network method which the client does not own.");
                    }
                    else if (owned.OwnershipMode == OwnershipMode.Server && sender.CurrentClientLocation != ClientLocation.Remote)
                    {
                        throw new SecurityException("Attempted to invoke network method which the client does not own.");
                    }
                    else if (owned.OwnershipMode == OwnershipMode.Public)
                    {
                        //do nothing, everyone owns this object.
                    }
                }
                if (!(target is INetworkObject) && !(target is NetworkClient))
                {
                    if (method.GetParameters()[0].ParameterType.IsSubclassDeep(typeof(NetworkClient)))
                    {
                        Log.Warning("Method marked secure takes a NetworkClient as the first argument, please replace this with NetworkHandle. Method: " + methodTarget.Method.Name);
                    }
                }
            }
            NetworkInvocationPacket packet = new NetworkInvocationPacket
            {
                NetworkIDTarget = targetID,
#pragma warning disable CS0618 // Type or member is obsolete
                MethodName = string.Empty,
#pragma warning restore CS0618 // Type or member is obsolete
                MethodIndex = index
            };
            foreach (object arg in args)
            {
                SerializedData data = ByteConvert.Serialize(arg);
                packet.Arguments.Add(data);
            }
            packet.TargetType = target.GetType();
            int callbackID = _networkInvocations.GetFirstEmptySlot();
            _networkInvocations.Add(callbackID);
            packet.CallbackID = callbackID;
            packet.IgnoreResult = ignoreResult;
            if (invokable.Priority)
            {
                packet.Flags |= PacketFlags.Priority;
            }
            else
            {
                packet.Flags &= ~PacketFlags.Priority;
            }
            if (invokable.KeepOrdered)
            {
                packet.Flags |= PacketFlags.KeepInOrder;
            }
            else
            {
                packet.Flags &= ~PacketFlags.KeepInOrder;
            }
            if (ignoreResult && invokable.Broadcast && NetworkManager.WhereAmI == ClientLocation.Remote)
            {
                Delegate @delegate = Delegate.CreateDelegate(target.GetType(), method);
                if (@delegate == null)
                {
#pragma warning disable CS0612 // Type or member is obsolete
                    NetworkServer.NetworkInvokeOnAll(target, method.Name, args);
#pragma warning restore CS0612 // Type or member is obsolete
                }
                else
                {
                    NetworkServer.NetworkInvokeOnAll(@delegate, args);
                }
            }
            else
            {
                sender.Send(packet);
            }
            if (invokable.CallLocal)
            {
                NetworkInvokeInternal(packet, sender, true);
            }
            return packet;
        }

        [Obsolete("Prefer delegate overload over method name string.")]
        public static NetworkInvocationCallback<T> NetworkInvoke<T>(object target, NetworkClient sender, string methodName, params object[] args)
        {
            NetworkInvocationPacket packet = NetworkInvoke(target, sender, methodName, args, false);
            return new NetworkInvocationCallback<T>(packet.CallbackID);
        }

        /// <summary>
        /// Invoke a delegate
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="sender"></param>
        /// <param name="delegate"></param>
        /// <param name="args"></param>
        /// <returns></returns>
        public static NetworkInvocationCallback<T> NetworkInvoke<T>(NetworkClient sender, Delegate @delegate, params object[] args)
        {
            NetworkInvocationPacket packet = NetworkInvoke(sender, @delegate, args, false);
            return new NetworkInvocationCallback<T>(packet.CallbackID);
        }

        /// <summary>
        /// Performs a network call to run <paramref name="delegate"/>, you will recieve a call to <paramref name="callback"/>.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="sender"></param>
        /// <param name="delegate"></param>
        /// <param name="callback"></param>
        /// <param name="args"></param>
        public static void NetworkInvoke<T>(NetworkClient sender, Delegate @delegate, Action<NetworkHandle, T> callback, params object[] args)
        {
            NetworkInvocationPacket packet = NetworkInvoke(sender, @delegate, args, false);
            OnNetworkInvocationResult += (result) =>
            {
                NetworkHandle handle = new NetworkHandle(sender, result);
                T data = ByteConvert.Deserialize<T>(result.Result, out int _);
                callback(handle, data);
            };
        }

        /// <summary>
        /// Performs an async remote call.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="sender"></param>
        /// <param name="delegate"></param>
        /// <param name="token"></param>
        /// <param name="args"></param>
        /// <returns></returns>
        public static Task<T> NetworkInvokeAsync<T>(NetworkClient sender, Delegate @delegate, CancellationToken token = default, params object[] args)
        {
            TaskCompletionSource<T> tcs = new TaskCompletionSource<T>(TaskCreationOptions.None);
            CancellationTokenRegistration registration = default;

            if (token.CanBeCanceled)
            {
                registration = token.Register(() =>
                {
                    tcs.TrySetCanceled(token);
                });
            }

            OnNetworkInvocationResult += (result) =>
            {
                T data = ByteConvert.Deserialize<T>(result.Result, out int _);
                tcs.SetResult(data);
            };

            NetworkInvoke(sender, @delegate, args, false);
            return tcs.Task;
        }

        /// <summary>
        /// Tries to call a NetworkInvokeOnClient method and get its return. This method will block the calling thread until the remote method has returned. <b>Do not call this on the thread that reads packets, this will freeze the application as the thread will wait forever.</b>
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="target"></param>
        /// <param name="sender"></param>
        /// <param name="methodName"></param>
        /// <param name="args"></param>
        /// <param name="msTimeOut"></param>
        /// <returns></returns>
        [Obsolete("Prefer delegate overload over method name string.")]
        public static T NetworkInvokeBlocking<T>(object target, NetworkClient sender, string methodName, object[] args, float msTimeOut = 5000)
        {
            if (args == null)
            {
                args = Array.Empty<object>();
            }
            NetworkInvocationPacket packet = NetworkInvoke(target, sender, methodName, args, false);
            MethodInfo method = target.GetType().GetMethodsDeep(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).FirstOrDefault(x => x.Name == methodName);
            if (method != null && method.ReturnType == typeof(void))
            {
                return default;
            }
            Stopwatch stopwatch = Stopwatch.StartNew();
            NetworkResultAwaiter networkResultAwaiter = new NetworkResultAwaiter(packet.CallbackID);
            while (!networkResultAwaiter.HasResult)
            {
                if (!sender.IsTransportConnected)
                {
                    Log.Error($"NetworkInvokeOnClient on method {methodName} failed because the NetworkClient is not connected.");
                    break;
                }
                if (stopwatch.ElapsedMilliseconds > msTimeOut)
                {
                    Log.Error($"NetworkInvokeOnClient on method {methodName} timed out after {msTimeOut}ms of waiting.");
                    break;
                }
            }
            //Log.Debug($"NetworkInvokeOnClient on {methodName} successfully returned and took {stopwatch.ElapsedMilliseconds}ms");
            NetworkInvokationResultPacket resultPacket = networkResultAwaiter.ResultPacket;
            if (resultPacket == null)
            {
                Log.Error($"NetworkInvokeOnClient on method {methodName} failed remotely! Error: null");
                return default;
            }
            if (!resultPacket.Success)
            {
                Log.Error($"NetworkInvokeOnClient on method {methodName} failed remotely! Error: " + resultPacket.ErrorMessage);
                return default;
            }
            object result = ByteConvert.Deserialize(resultPacket.Result, out int read);
            if (result == null)
            {
                return default;
            }
            else
            {
                return (T)result;
            }
        }

        public static T NetworkInvokeBlocking<T>(NetworkClient sender, Delegate target, object[] args, float msTimeOut = 5000)
        {
            if (args == null)
            {
                args = Array.Empty<object>();
            }
            NetworkInvocationPacket packet = NetworkInvoke(sender, target, args, false);
            MethodInfo method = GetNetworkObjectData(target.Target.GetType()).IndexToMethod[packet.MethodIndex];
            if (method != null && method.ReturnType == typeof(void))
            {
                return default;
            }
            Stopwatch stopwatch = Stopwatch.StartNew();
            NetworkResultAwaiter networkResultAwaiter = new NetworkResultAwaiter(packet.CallbackID);
            while (!networkResultAwaiter.HasResult)
            {
                if (!sender.IsTransportConnected)
                {
                    Log.Error($"NetworkInvokeOnClient on method {target.Method.Name} failed because the NetworkClient is not connected.");
                    break;
                }
                if (stopwatch.ElapsedMilliseconds > msTimeOut)
                {
                    Log.Error($"NetworkInvokeOnClient on method {target.Method.Name} timed out after {msTimeOut}ms of waiting.");
                    break;
                }
            }
            //Log.Debug($"NetworkInvokeOnClient on {methodName} successfully returned and took {stopwatch.ElapsedMilliseconds}ms");
            NetworkInvokationResultPacket resultPacket = networkResultAwaiter.ResultPacket;
            if (resultPacket == null)
            {
                Log.Error($"NetworkInvokeOnClient on method {target.Method.Name} failed remotely! Error: null");
                return default;
            }
            if (!resultPacket.Success)
            {
                Log.Error($"NetworkInvokeOnClient on method {target.Method.Name} failed remotely! Error: " + resultPacket.ErrorMessage);
                return default;
            }
            object result = ByteConvert.Deserialize(resultPacket.Result, out int _);
            if (result == null)
            {
                return default;
            }
            else
            {
                return (T)result;
            }
        }

        public static async Task<T> NetworkInvokeAsync<T>(NetworkClient sender, Delegate target, object[] args, float msTimeOut = 5000)
        {
            if (args == null)
            {
                args = Array.Empty<object>();
            }
            NetworkInvocationPacket packet = NetworkInvoke(sender, target, args, false);
            MethodInfo method = GetNetworkObjectData(target.Target.GetType()).IndexToMethod[packet.MethodIndex];
            if (method != null && method.ReturnType == typeof(void))
            {
                return default;
            }
            Stopwatch stopwatch = Stopwatch.StartNew();
            NetworkResultAwaiter networkResultAwaiter = new NetworkResultAwaiter(packet.CallbackID);
            bool awaitResult = await networkResultAwaiter.Semaphore.WaitAsync(timeout: new TimeSpan(0, 0, 0, 0, milliseconds: (int)msTimeOut));
            if (!awaitResult)
            {
                stopwatch.Stop();
                Log.Error($"Unable to enter semaphore. Did I time out? Took {stopwatch.ElapsedMilliseconds}ms.");
                return default;
            }
            while (!networkResultAwaiter.HasResult)
            {
                if (!sender.IsTransportConnected)
                {
                    stopwatch.Stop();
                    Log.Error($"NetworkInvokeOnClient on method {target.Method.Name} failed because the NetworkClient is not connected.");
                    break;
                }
                if (stopwatch.ElapsedMilliseconds > msTimeOut)
                {
                    stopwatch.Stop();
                    Log.Error($"NetworkInvokeOnClient on method {target.Method.Name} timed out after {msTimeOut}ms of waiting.");
                    break;
                }
            }
            //Log.Debug($"NetworkInvokeOnClient on {methodName} successfully returned and took {stopwatch.ElapsedMilliseconds}ms");
            NetworkInvokationResultPacket resultPacket = networkResultAwaiter.ResultPacket;
            if (resultPacket == null)
            {
                Log.Error($"NetworkInvokeOnClient on method {target.Method.Name} failed remotely! Error: null");
                return default;
            }
            if (!resultPacket.Success)
            {
                Log.Error($"NetworkInvokeOnClient on method {target.Method.Name} failed remotely! Error: " + resultPacket.ErrorMessage);
                return default;
            }
            object result = ByteConvert.Deserialize(resultPacket.Result, out int _);
            if (result == null)
            {
                return default;
            }
            else
            {
                return (T)result;
            }
        }

        public static void ImportAssembly(object value)
        {
            if (value is Assembly assembly)
            {
                ImportAssembly(assembly);
                return;
            }
            ImportAssembly(value.GetType().Assembly);
        }

        #endregion
    }


    /// <summary>
    /// Defines information object a custom <see cref="INetworkObject"/> spawner.
    /// </summary>
    public class NetworkObjectSpawner
    {
        public NetworkManager.NetworkSpawnerDelegate Spawner;

        public bool AllowSubclasses;

        public Type TargetType;

        public override string ToString()
        {
            return $"Delegate: {Spawner.Method.Name}, Target Type: {TargetType}, Allows Subclasses?: {AllowSubclasses}";
        }
    }

    /// <summary>
    /// Cache of all information captured via reflection.
    /// </summary>
    public class NetworkObjectData
    {
        public Dictionary<Type, List<PacketListenerData>> Listeners;

        public List<FieldInfo> SyncVars;

        public Dictionary<MethodInfo, NetworkInvokable> Invocables;

        public Dictionary<int, MethodInfo> IndexToMethod;

        public Dictionary<MethodInfo, int> MethodToIndex;

        public Dictionary<Type, List<Delegate>> MessageListeners;

        public Type TargetObject;

        public override string ToString()
        {
            string listenerResult = "";
            foreach (Type listener in Listeners.Keys)
            {
                listenerResult += $"Type: {listener}, Methods: {string.Join(" | ", Listeners[listener].Select(x => x.ToString()))}";
            }
            return $"Type: {TargetObject.FullName}, Packet Listeners: {listenerResult}, SyncVars: {string.Join(", ", SyncVars.Select(x => x.Name))}, Invokables: {string.Join(", ", Invocables.Keys)}";
        }
    }

    public class PacketListenerData
    {
        public PacketListener Attribute;

        public MethodInfo AttachedMethod;

        public override string ToString()
        {
            return $"Target Packet Type: {Attribute.DefinedType}, Method: {AttachedMethod.Name}";
        }
    }
}
