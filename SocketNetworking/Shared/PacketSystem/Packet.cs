using System;
using System.Net;
using SocketNetworking.Shared.Exceptions;
using SocketNetworking.Shared.PacketSystem.TypeWrappers;
using SocketNetworking.Shared.Serialization;

namespace SocketNetworking.Shared.PacketSystem
{
    /// <summary>
    /// Base class for all <see cref="Packet"/>s.
    /// </summary>
    public class Packet
    {
        /// <summary>
        /// The maximum size of a packet.
        /// </summary>
        public static int MaxPacketSize
        {
            get
            {
                return _maxPacketSize;
            }
        }

        private static readonly int _maxPacketSize = ushort.MaxValue;

        /// <summary>
        /// Will serialize the given <paramref name="value"/> with <see cref="ByteConvert.Serialize(object)"/>.
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public static byte[] SerializeSupportedType(object value)
        {
            return ByteConvert.Serialize(value).Data;
        }

        /// <summary>
        /// Read the first values of a packet to determine what kind it is.
        /// </summary>
        /// <param name="data">
        /// Raw <see cref="byte[]"/> of network data.
        /// </param>
        /// <returns>
        /// An instance of the <see cref="PacketHeader"/> structure with all fields filled in.
        /// </returns>
        public static PacketHeader ReadPacketHeader(byte[] data)
        {
            return PacketHeader.GetHeader(data);
        }

        /// <summary>
        /// This is unreliable. Do not use this to calculate any size.
        /// </summary>
        public int Size { get; set; } = 0;

        /// <summary>
        /// PacketType used to determine if the library should look for Listeners or handle internally.
        /// </summary>
        public virtual PacketType Type { get; } = PacketType.None;

        /// <summary>
        /// <see cref="PacketFlags"/> are used to determine metadata about the packet, such as encryption status or compression. Default value is <see cref="PacketFlags.None"/>. Setting this value on the sender applies the flags in transit, setting these flags otherwise causes no effects.
        /// </summary>
        public virtual PacketFlags Flags
        {
            get;
            set;
        } = PacketFlags.None;

        /// <summary>
        /// Method ensures that the <see cref="PacketFlags"/> set in <see cref="Flags"/> are not conflicting. 
        /// </summary>
        /// <returns>
        /// Either <see cref="true"/> for a successful validation or <see cref="false"/> for a failed one.
        /// </returns>
        public virtual bool ValidateFlags()
        {
            if (Flags.HasFlag(PacketFlags.AsymmetricalEncrypted) && Flags.HasFlag(PacketFlags.SymmetricalEncrypted))
            {
                return false;
            }
            return true;
        }

        /// <summary>
        /// The Destination of the packet.
        /// </summary>
        public IPEndPoint Destination { get; set; } = new IPEndPoint(IPAddress.Loopback, 0);

        /// <summary>
        /// The source of the packet. This isn't trusted on the receiving client, so it will be overwritten.
        /// </summary>
        public IPEndPoint Source { get; set; } = new IPEndPoint(IPAddress.Loopback, 0);

        /// <summary>
        /// The Unix timestamp when the <see cref="Packet"/> was sent in milliseconds
        /// </summary>
        public long SendTime { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        /// <summary>
        /// This method will validate the packet and modify it as needed. For example, it will change flags if need be, or the content if it isn't properly defined.
        /// </summary>
        /// <returns>
        /// true if the validation succeeds, false otherwise.
        /// </returns>
        public virtual bool ValidatePacket()
        {
            return true;
        }

        /// <summary>
        /// Function called to serialize packets. Ensure you get the return type of this function because you'll need to add on to that array. creating a new array will cause issues.
        /// </summary>
        /// <returns>
        /// A <see cref="ByteWriter"/> which represents the packet being written, it is suggested you use this as your writer when creating subclasses.
        /// </returns>
        public virtual ByteWriter Serialize()
        {
            ByteWriter writer = new ByteWriter();
            writer.WriteByte((byte)Type);
            writer.WriteShort((short)Flags);
            SerializableIPEndPoint destination = new SerializableIPEndPoint(Destination);
            SerializableIPEndPoint source = new SerializableIPEndPoint(Source);
            writer.WriteWrapper<SerializableIPEndPoint, IPEndPoint>(destination);
            writer.WriteWrapper<SerializableIPEndPoint, IPEndPoint>(source);
            writer.WriteLong(SendTime);
            return writer;
        }

        /// <summary>
        /// Deserialize the packet, always call the base function at the top of your override. Do not create new PacketReaders, use the one provided instead.
        /// </summary>
        /// <returns>
        /// The current <see cref="ByteReader"/> instance
        /// </returns>
        public virtual ByteReader Deserialize(byte[] data)
        {
            ByteReader reader = new ByteReader(data);
            Size = reader.ReadInt();
            PacketType type = (PacketType)reader.ReadByte();
            if (type != Type)
            {
                throw new NetworkConversionException("Given network data doesn't match packets internal data type. Either routing failed, or deserialization failed.");
            }
            Flags = (PacketFlags)reader.ReadShort();
            Destination = reader.ReadWrapper<SerializableIPEndPoint, IPEndPoint>();
            Source = reader.ReadWrapper<SerializableIPEndPoint, IPEndPoint>();
            SendTime = reader.ReadLong();
            return reader;
        }

        public override string ToString()
        {
            string result = $"Size: {Size}, Type: {Type}, Flags: {Flags.GetActiveFlagsString()}, Destination: {Destination?.ToString()}, Source: {Source?.ToString()}, SendTime: {SendTime}";
            return result;
        }
    }

    /// <summary>
    /// Represents the first fields of a packet in a nicer way, to get this from a raw <see cref="byte[]"/> use <see cref="Packet.ReadPacketHeader(byte[])"/>
    /// </summary>
    public struct PacketHeader
    {
        /// <summary>
        /// Maximum size of the header (in bytes).
        /// </summary>
        public const int HeaderLength = sizeof(int) + sizeof(byte) + sizeof(short);

        /// <summary>
        /// Packet Size, including the initial 4 byte size value. (of this header).
        /// </summary>
        public int Size;
        /// <summary>
        /// Packet Type
        /// </summary>
        public PacketType Type;
        /// <summary>
        /// Packet Flags
        /// </summary>
        public PacketFlags Flags;


        public PacketHeader(PacketType type, int size)
        {
            Type = type;
            Size = size;
            Flags = PacketFlags.None;
        }

        public PacketHeader(int size, PacketType type, PacketFlags flags)
        {
            Size = size;
            Type = type;
            Flags = flags;
        }

        /// <summary>
        /// Gets a <see cref="PacketHeader"/> using at minimum <see cref="PacketHeader.HeaderLength"/> bytes of data.
        /// </summary>
        /// <param name="data">
        /// A <see cref="PacketHeader.HeaderLength"/> <see cref="byte"/> long array to use to fetch the packet header.
        /// </param>
        /// <returns>
        /// The completed <see cref="PacketHeader"/>
        /// </returns>
        /// <exception cref="ArgumentOutOfRangeException"></exception>
        public static PacketHeader GetHeader(byte[] data)
        {
            if (data == null)
            {
                return new PacketHeader();
            }
            if (data.Length < HeaderLength)
            {
                throw new ArgumentOutOfRangeException("data", $"Data must be at least {HeaderLength} bytes long!");
            }
            ByteReader reader = new ByteReader(data);
            int size = reader.ReadInt();
            PacketType type = (PacketType)reader.ReadByte();
            PacketFlags flags = (PacketFlags)reader.ReadShort();
            return new PacketHeader(size, type, flags);
        }

        public override bool Equals(object obj)
        {
            return obj is PacketHeader header &&
                   Size == header.Size &&
                   Type == header.Type &&
                   Flags == header.Flags;
        }

        public override int GetHashCode()
        {
            int hashCode = 1261777533;
            hashCode = hashCode * -1521134295 + Size.GetHashCode();
            hashCode = hashCode * -1521134295 + Type.GetHashCode();
            hashCode = hashCode * -1521134295 + Flags.GetHashCode();
            return hashCode;
        }

        public override string ToString()
        {
            return $"Size: {Size}, Type: {Type}, Flags: {Flags.GetActiveFlagsString()}";
        }
    }
}
