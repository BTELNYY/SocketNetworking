using System;
using System.IO;
using System.Linq;
using SocketNetworking.Shared.Transports;

namespace SocketNetworking.Shared.Streams
{
    public class NetworkChannel : Stream
    {
        public NetworkChannel(NetworkTransport transport, ChannelFlags flags)
        {
            Transport = transport;
            Flags = flags;
        }

        public bool Open { get; set; } = false;

        public ChannelFlags Flags { get; }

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
            var result = Transport.Receive();
            Array.Copy(result.Item1, 0, buffer, offset, count);
            return Math.Min(count, result.Item1.Length);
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

    [Flags]
    public enum ChannelFlags : byte
    {
        None = 0,
        Read = 0b0000001,
        Write = 0b0000010,
        Reliable = 0b0000100,
    }
}
