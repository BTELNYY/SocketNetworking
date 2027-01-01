using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using SocketNetworking.Shared.Exceptions;
using SocketNetworking.Shared.PacketSystem;

namespace SocketNetworking.Shared.Serialization
{
    /// <summary>
    /// Provides buffer manipulation methods.
    /// </summary>
    public class ByteWriter
    {
        object _lock = new object();

        /// <summary>
        /// The current length of the buffer.
        /// </summary>
        public long Length
        {
            get
            {
                lock (_lock)
                {
                    return _workingSetData.Length;
                }
            }
        }

        /// <summary>
        /// The written data buffer.
        /// </summary>
        public byte[] Data
        {
            get
            {
                lock (_lock)
                {
                    return _workingSetData;
                }
            }
        }

        private byte[] _workingSetData = new byte[] { };

        public ByteWriter()
        {
            _workingSetData = new byte[0];
        }

        public ByteWriter(byte[] existingData)
        {
            _workingSetData = existingData;
        }


        private Stream _stream;

        /// <summary>
        /// Allows for the usage of a <see cref="Stream"/> as the data destination. Note that operations cannot move more bytes than <see cref="int.MaxValue"/>, although you can split it up into several operations if needed.
        /// </summary>
        /// <param name="stream"></param>
        public ByteWriter(Stream stream)
        {
            this._stream = stream;
        }

        private int _written;

        /// <summary>
        /// Amount of bytes written.
        /// </summary>
        public int Written
        {
            get
            {
                if (_stream != null)
                {
                    return _written;
                }
                return _workingSetData.Length;
            }
        }

        ~ByteWriter()
        {
            _workingSetData = null;
        }

        /// <summary>
        /// Writes a <see cref="byte"/> array to the buffer. No prefix is added.
        /// </summary>
        /// <param name="data"></param>
        public void Write(byte[] data)
        {
            lock (_lock)
            {
                _written += data.Length;
                if (_stream == null)
                {
                    _workingSetData = _workingSetData.FastConcat(data).ToArray();
                }
                else
                {
                    _stream.Write(data, 0, data.Length);
                }
            }
        }

        /// <summary>
        /// Writes the XML version of <paramref name="value"/> as a <see langword="string"/>. If serialization fails, <see cref="string.Empty"/> will be written.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="value"></param>
        public void WriteXML<T>(T value)
        {
            string xml = value.ToXML<T>();
            WriteString(xml);
        }

        /// <summary>
        /// Identical to <see cref="WriteXML{T}(T)"/> but does not use generics.
        /// </summary>
        /// <param name="value"></param>
        public void WriteXML(object value)
        {
            string xml = value.ToXML();
            WriteString(xml);
        }

        /// <summary>
        /// Writes the <paramref name="value"/> by wrapping it in a <see cref="SerializedData"/> struct.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="value"></param>
        public void WriteObject<T>(T value)
        {
            lock (_lock)
            {
                SerializedData data = ByteConvert.Serialize(value);
                WritePacketSerialized<SerializedData>(data);
            }
        }

        /// <summary>
        /// Writes a <see cref="IByteSerializable"/>.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="serializable"></param>
        public void WritePacketSerialized<T>(IByteSerializable serializable)
        {
            lock (_lock)
            {
                byte[] data = serializable.Serialize().Data;
                WriteInt(data.Length);
                Write(data);
            }
        }

        /// <summary>
        /// Writes <paramref name="any"/> to the buffer by trying to find a <see cref="TypeWrapper{T}"/> for it. If none is found, a <see cref="NetworkConversionException"/> is thrown.
        /// </summary>
        /// <param name="any"></param>
        /// <exception cref="NetworkConversionException"></exception>
        public void WriteWrapper(object any)
        {
            lock (_lock)
            {
                Type type = any.GetType();
                if (!NetworkManager.TypeToTypeWrapper.ContainsKey(type))
                {
                    throw new NetworkConversionException("No type wrapper for type: " + type.FullName);
                }
                object wrapper = Activator.CreateInstance(NetworkManager.TypeToTypeWrapper[type]);
                //Hacky fix.
                if (wrapper is ITypeWrapper typeWrapper)
                {
                    if (typeWrapper.GetContainedType() != any.GetType())
                    {
                        throw new NetworkConversionException($"Type wrapper {wrapper.GetType().Name} is not intended for type: " + type.FullName);
                    }
                    typeWrapper.RawValue = any;
                    byte[] result = typeWrapper.SerializeRaw();
                    WriteByteArray(result);
                }
                else
                {
                    throw new NetworkConversionException("Type wrapper is not ITypeWrapper for type: " + type.FullName);
                }
            }
        }

        /// <summary>
        /// Writes <paramref name="value"/> using the provided <see cref="TypeWrapper{T}"/> as <typeparamref name="T"/>. <typeparamref name="K"/> is the type of <paramref name="value"/>.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <typeparam name="K"></typeparam>
        /// <param name="value"></param>
        public void WriteWrapper<T, K>(T value) where T : TypeWrapper<K>
        {
            lock (_lock)
            {
                byte[] data = value.Serialize();
                WriteByteArray(data);
            }
        }

        /// <summary>
        /// Writes a <see cref="byte"/> array to the buffer. Unlike <see cref="Write(byte[])"/>, this method will prepend an <see cref="int"/> to represent the length of the <paramref name="data"/>. Throws an <see cref="NetworkConversionException"/> if a failsafe condition is triggered where the length of the <paramref name="data"/> + 4 + the old buffer length does not equal <see cref="Length"/>.
        /// </summary>
        /// <param name="data"></param>
        /// <exception cref="NetworkConversionException"></exception>
        public void WriteByteArray(byte[] data)
        {
            lock (_lock)
            {
                if (data.Length > ushort.MaxValue)
                {
                    throw new NetworkConversionException("Byte array too long!");
                }
                int oldLength = Written;
                int expectedLength = sizeof(ushort) + data.Length + Written;
                WriteUShort((ushort)data.Length);
                if (data.Length == 0)
                {
                    return;
                }
                Write(data);
                if (Written != expectedLength)
                {
                    throw new NetworkConversionException($"Wrote an invalid byte array! Expected: {expectedLength}, Actual: {Written}");
                }
            }
        }

        /// <summary>
        /// Writes a byte array with maximum size of <see cref="long.MaxValue"/>.
        /// </summary>
        /// <param name="data"></param>
        /// <exception cref="NetworkConversionException"></exception>
        public void WriteLongByteArray(byte[] data)
        {
            lock (_lock)
            {
                int oldLength = Written;
                int expectedLength = sizeof(long) + data.Length + Written;
                WriteLong(data.LongLength);
                if (data.Length == 0)
                {
                    return;
                }
                Write(data);
                if (Written != expectedLength)
                {
                    throw new NetworkConversionException($"Wrote an invalid byte array! Expected: {expectedLength}, Actual: {Written}");
                }
            }
        }

        /// <summary>
        /// Writes a <see cref="Packet"/> to the buffer.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="packet"></param>
        public void WritePacket<T>(T packet) where T : Packet
        {
            lock (_lock)
            {
                byte[] packetData = packet.Serialize().Data;
                WriteInt(packetData.Length);
                Write(packetData);
            }
        }

        /// <summary>
        /// Writes a <see cref="Guid"/> to the buffer.
        /// </summary>
        /// <param name="guid"></param>
        public void WriteGuid(Guid guid)
        {
            lock (_lock)
            {
                Write(guid.ToByteArray());
            }
        }

        /// <summary>
        /// Writes a <see cref="byte"/> to the buffer.
        /// </summary>
        /// <param name="data"></param>
        public void WriteByte(byte data)
        {
            lock (_lock)
            {
                Write(new byte[] { data });
            }
        }

        /// <summary>
        /// Writes a <see cref="sbyte"/> to the buffer.
        /// </summary>
        /// <param name="data"></param>
        public void WriteSByte(sbyte data)
        {
            lock (_lock)
            {
                byte written = Convert.ToByte(data);
                Write(new byte[] { written });
            }
        }

        /// <summary>
        /// Writes a <see cref="long"/> to the buffer.
        /// </summary>
        /// <param name="data"></param>
        public void WriteLong(long data)
        {
            lock (_lock)
            {
                byte[] result = BitConverter.GetBytes(IPAddress.HostToNetworkOrder(data));
                Write(result);
            }
        }

        /// <summary>
        /// Writes a <see cref="int"/> to the buffer.
        /// </summary>
        /// <param name="data"></param>
        public void WriteInt(int data)
        {
            lock (_lock)
            {
                int network = IPAddress.HostToNetworkOrder(data);
                byte[] result = BitConverter.GetBytes(network);
                Write(result);
            }
        }

        /// <summary>
        /// Writes a <see cref="short"/> to the buffer.
        /// </summary>
        /// <param name="data"></param>
        public void WriteShort(short data)
        {
            lock (_lock)
            {
                byte[] result = BitConverter.GetBytes(IPAddress.HostToNetworkOrder(data));
                Write(result);
            }
        }

        /// <summary>
        /// Writes a <see cref="ulong"/> to the buffer.
        /// </summary>
        /// <param name="data"></param>
        public void WriteULong(ulong data)
        {
            lock (_lock)
            {
                byte[] result = BitConverter.GetBytes(IPAddress.HostToNetworkOrder((long)data));
                Write(result);
            }
        }

        /// <summary>
        /// Writes a <see cref="uint"/> to the buffer.
        /// </summary>
        /// <param name="data"></param>
        public void WriteUInt(uint data)
        {
            lock (_lock)
            {
                byte[] result = BitConverter.GetBytes(IPAddress.HostToNetworkOrder((int)data));
                Write(result);
            }
        }

        /// <summary>
        /// Writes a <see cref="ushort"/> to the buffer.
        /// </summary>
        /// <param name="data"></param>
        public void WriteUShort(ushort data)
        {
            lock (_lock)
            {
                byte[] result = BitConverter.GetBytes(IPAddress.HostToNetworkOrder((short)data));
                Write(result);
            }
        }

        /// <summary>
        /// Writes a <see cref="float"/> to the buffer.
        /// </summary>
        /// <param name="data"></param>
        public void WriteFloat(float data)
        {
            lock (_lock)
            {
                byte[] result = BitConverter.GetBytes(data);
                Write(result);
            }
        }

        /// <summary>
        /// Writes a <see cref="double"/> to the buffer.
        /// </summary>
        /// <param name="data"></param>
        public void WriteDouble(double data)
        {
            lock (_lock)
            {
                byte[] result = BitConverter.GetBytes(data);
                Write(result);
            }
        }

        /// <summary>
        /// Writes a <see cref="string"/> to the buffer. This method uses <see cref="WriteByteArray(byte[])"/> to write the <see cref="Encoding.UTF32"/> formatted string. Throws an <see cref="NetworkConversionException"/> if a failsafe condition is triggered where the new buffer length is not equal to the old buffer length + <see cref="string"/> byte array length.
        /// </summary>
        /// <param name="data"></param>
        /// <exception cref="NetworkConversionException"></exception>
        public void WriteString(string data)
        {
            lock (_lock)
            {
                byte[] bytes = Encoding.UTF32.GetBytes(data);
                int oldLength = Written;
                int expectedLength = bytes.Length + sizeof(ushort);
                WriteByteArray(bytes);
                if (oldLength + expectedLength != Written)
                {
                    throw new NetworkConversionException("StringWriter error.");
                }
            }
        }

        /// <summary>
        /// Writes a <see cref="bool"/> to the buffer. If you are writing a large amount of <see cref="bool"/>s, you should check out the <see cref="FlagsAttribute"/> for the <see cref="Enum"/> type as 1 <see cref="bool"/> is 1 byte.
        /// </summary>
        /// <param name="data"></param>
        public void WriteBool(bool data)
        {
            lock (_lock)
            {
                byte[] result = BitConverter.GetBytes(data);
                Write(result);
            }
        }
    }
}
