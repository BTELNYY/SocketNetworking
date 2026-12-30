using System;
using System.IO;
using System.Linq;
using SocketNetworking.Shared.Serialization;
using SocketNetworking.Shared.Transports;

namespace SocketNetworking.Shared.Streams
{
    public class NetworkChannel : Stream
    {
        public NetworkChannel(NetworkTransport transport, ChannelIdentity identity)
        {
            Transport = transport;
            Flags = identity.Flags;
            Id = identity.Id;
        }

        public bool Open { get; set; } = false;

        public ChannelFlags Flags { get; }

        public int Id { get; }

        public NetworkTransport Transport { get; }

        public override bool CanRead => Flags.HasFlag(ChannelFlags.Read);

        public override bool CanSeek => false;

        public override bool CanWrite => Flags.HasFlag(ChannelFlags.Write);

        public override long Length => throw new NotSupportedException();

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
            Transport.FlushBuffer();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (!CanRead)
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
            if (!CanWrite)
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
        Read = 0b0000001,
        Write = 0b0000010,
        Reliable = 0b0000100,
        All = 0b11111111,
    }
}
