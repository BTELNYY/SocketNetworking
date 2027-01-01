using System;
using System.IO;
using System.Linq;
using SocketNetworking.Shared.Serialization;
using SocketNetworking.Shared.Transports;

namespace SocketNetworking.Shared.Streams
{
    /// <summary>
    /// A network connected <see cref="Stream"/>. It is assumed that the developer will handle reading and writing rather than the library. You are responsible for reading and writing from the stream.
    /// </summary>
    public class NetworkChannel : Stream
    {
        public NetworkChannel(NetworkTransport transport, ChannelIdentity identity)
        {
            Transport = transport;
            Flags = identity.Flags;
            Id = identity.Id;
        }

        /// <summary>
        /// Whether or not the <see cref="NetworkChannel"/> is ready to send/receive data.
        /// </summary>
        public bool Open { get; set; } = false;

        /// <summary>
        /// Flags which the <see cref="NetworkChannel"/> uses.
        /// </summary>
        public ChannelFlags Flags { get; }

        /// <summary>
        /// The ID of the stream as defined by the client.
        /// </summary>
        public int Id { get; }

        /// <summary>
        /// The <see cref="NetworkTransport"/> which is used for sending and receiving data.
        /// </summary>
        public NetworkTransport Transport { get; }

        public override bool CanRead => Flags.HasFlag(ChannelFlags.Read);

        public override bool CanSeek => false;

        public override bool CanWrite => Flags.HasFlag(ChannelFlags.Write);

        public override long Length => throw new NotSupportedException();

        /// <summary>
        /// Number of bytes sent via this channels <see cref="NetworkTransport"/>.
        /// </summary>
        public ulong BytesSent => Transport.SentBytes;

        /// <summary>
        /// Number of bytes received sent via this channels <see cref="NetworkTransport"/>.
        /// </summary>
        public ulong BytesReceived => Transport.ReceivedBytes;

        public override long Position
        {
            get
            {
                throw new NotSupportedException();
            }
            set
            {
                throw new NotSupportedException();
            }
        }

        public override void Close()
        {
            Transport.Close();
            base.Close();
        }

        public override void Flush()
        {
            throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (!CanRead || !Open)
            {
                throw new NotSupportedException();
            }
            int read = 0;
            while (read < count)
            {
                int readNow = Transport.ReceiveRaw(buffer, offset, count);
                read += readNow;
            }
            return Math.Min(count, read);
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (!CanWrite || !Open)
            {
                throw new NotSupportedException();
            }
            if (Transport.MaximumSendBytes != -1)
            {
                int usable = count - (count % Transport.MaximumSendBytes);
                for (int i = offset; i < usable; i += Transport.MaximumSendBytes)
                {
                    Transport.Send(buffer.Skip(i).Take(Transport.MaximumSendBytes).ToArray());
                }
                Transport.Send(buffer.Skip(offset + usable).Take(count - usable).ToArray());
            }
            else
            {
                Transport.Send(buffer.Skip(offset).Take(count).ToArray());
            }
        }
    }

    /// <summary>
    /// Represents the identity of the <see cref="NetworkChannel"/>.
    /// </summary>
    public struct ChannelIdentity : IByteSerializable
    {
        public ChannelFlags Flags;

        public int Id;

        public ByteReader Deserialize(byte[] data)
        {
            ByteReader reader = new ByteReader(data);
            Flags = (ChannelFlags)reader.ReadByte();
            Id = reader.ReadInt();
            return reader;
        }

        public int GetLength()
        {
            return sizeof(byte) + sizeof(int);
        }

        public ByteWriter Serialize()
        {
            ByteWriter writer = new ByteWriter();
            writer.WriteByte((byte)Flags);
            writer.WriteInt(Id);
            return writer;
        }
    }

    [Flags]
    public enum ChannelFlags : byte
    {
        None = 0,
        /// <summary>
        /// Set to allow reading.
        /// </summary>
        Read = 0b0000001,
        /// <summary>
        /// Set to allow writing.
        /// </summary>
        Write = 0b0000010,
        All = 0b11111111,
    }
}
