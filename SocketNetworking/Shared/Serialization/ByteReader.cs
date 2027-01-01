using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using SocketNetworking.Shared.Exceptions;
using SocketNetworking.Shared.PacketSystem;

namespace SocketNetworking.Shared.Serialization
{
    /// <summary>
    /// Provides Packet reading capabilities by reading values from the contained byte array.
    /// </summary>
    public class ByteReader
    {
        object _lock = new object();

        /// <summary>
        /// Represents the original untouched data fed into the class. This data is not changed by any method.
        /// Meaning, This is the original data you gave in the constructor.
        /// </summary>
        public byte[] RawData { get; private set; }

        /// <summary>
        /// Amount of bytes that are unread
        /// </summary>
        public int DataLength
        {
            get
            {
                lock (_lock)
                {
                    if (_stream != null)
                    {
                        return (int)_stream.Length;
                    }
                    return _workingSetData.Length;
                }
            }
        }

        /// <summary>
        /// Is the buffer empty?
        /// </summary>
        public bool IsEmpty
        {
            get
            {
                lock (_lock)
                {
                    if (_stream != null)
                    {
                        return _stream.Length == 0;
                    }
                    return _workingSetData.Length == 0;
                }
            }
        }

        private byte[] _workingSetData = new byte[] { };

        private int _bytesRead = 0;

        /// <summary>
        /// Represents how many bytes have been removed from the working set compared to the original data, or how many bytes you have read from the array.
        /// </summary>
        public int ReadBytes
        {
            get
            {
                lock (_lock)
                {
                    if (_stream == null)
                    {
                        return RawData.Length - _workingSetData.Length;
                    }
                    else
                    {
                        return _bytesRead;
                    }
                }
            }
        }

        public ByteReader(byte[] data)
        {
            byte[] newBuff = new byte[data.Length];
            Array.Copy(data, newBuff, data.Length);
            RawData = newBuff;
            _workingSetData = RawData;
        }

        private Stream _stream;

        /// <summary>
        /// Allows for the usage of a <see cref="Stream"/> as the data source. Note that operations cannot move more bytes than <see cref="int.MaxValue"/>, although you can split it up into several operations if needed.
        /// </summary>
        /// <param name="stream"></param>
        public ByteReader(Stream stream)
        {
            this._stream = stream;
        }

        public ByteReader(byte[] data, bool showDebug) : this(data)
        {
            if (showDebug)
            {
                string result = Encoding.UTF8.GetString(data, 0, data.Length);
                Log.GlobalDebug(result);
            }
        }

        ~ByteReader()
        {
            _workingSetData = null;
            RawData = null;
        }

        /// <summary>
        /// Removes a specific amount of <see langword="byte"/>s from the buffer.
        /// </summary>
        /// <param name="length"></param>
        /// <exception cref="NetworkConversionException"></exception>
        public void Remove(int length)
        {
            lock (_lock)
            {
                int oldLength = _workingSetData.Length;
                _workingSetData = _workingSetData.RemoveFromStart(length);
                if (oldLength - length != _workingSetData.Length)
                {
                    throw new NetworkConversionException($"Remove From Start failed. Expected: {oldLength - length}, Got: {_workingSetData.Length}.");
                }
            }
        }

        /// <summary>
        /// Removes a specific amount of <see langword="byte"/>s from the buffer.
        /// </summary>
        /// <param name="length"></param>
        /// <exception cref="NetworkConversionException"></exception>
        public void Remove(long length)
        {
            lock (_lock)
            {
                int oldLength = _workingSetData.Length;
                _workingSetData = _workingSetData.RemoveFromStart(length);
                if (oldLength - length != _workingSetData.Length)
                {
                    throw new NetworkConversionException($"Remove From Start failed. Expected: {oldLength - length}, Got: {_workingSetData.Length}.");
                }
            }
        }

        /// <summary>
        /// Reads XML by using <see cref="ReadString"/>. If Deserialization fails, <see langword="default"/> will be returned.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <returns></returns>
        public T ReadXML<T>()
        {
            string xml = ReadString();
            return xml.FromXML<T>();
        }

        /// <summary>
        /// Identical to <see cref="ReadXML{T}()"/> but does not use generics.
        /// </summary>
        /// <param name="type"></param>
        /// <returns></returns>
        public object ReadXML(Type type)
        {
            string xml = ReadString();
            return xml.FromXML(type);
        }

        /// <summary>
        /// Tries to read a <see cref="SerializedData"/> object and then casts its contained value to <typeparamref name="T"/>.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <returns></returns>
        public T ReadObject<T>()
        {
            lock (_lock)
            {
                try
                {
                    SerializedData data = ReadPacketSerialized<SerializedData>();
                    object obj = ByteConvert.Deserialize(data, out int read);
                    return (T)obj;
                }
                catch (Exception ex)
                {
                    Log.GlobalError($"Error in deserialization of type {typeof(T)}! \n{ex}");
                    return default;
                }
            }
        }

        /// <summary>
        /// Reads <paramref name="length"/> <see cref="byte"/>s from the buffer, then calls the <see cref="Remove(int)"/> method to remove <paramref name="length"/> <see cref="byte"/>s.
        /// </summary>
        /// <param name="length"></param>
        /// <returns></returns>
        public byte[] Read(int length)
        {
            lock (_lock)
            {
                if (_stream != null)
                {
                    byte[] buffer = new byte[length];
                    _stream.Read(buffer, 0, length);
                    return buffer;
                }
                byte[] data = _workingSetData.Take(length).ToArray();
                Remove(length);
                return data;
            }
        }

        public byte[] Read(long length)
        {
            lock (_lock)
            {
                if (_stream != null)
                {
                    byte[] buffer = new byte[length];
                    _stream.Read(buffer, 0, (int)length);
                    return buffer;
                }
                byte[] data = _workingSetData.TakeLong(length).ToArray();
                Remove(length);
                return data;
            }
        }

        /// <summary>
        /// Does the same as <see cref="Read(int)"/>, but does not call <see cref="Remove(int)"/>.
        /// </summary>
        /// <param name="length"></param>
        /// <returns></returns>
        public byte[] ReadNoRemove(int length)
        {
            lock (_lock)
            {
                byte[] data = _workingSetData.Take(length).ToArray();
                return data;
            }
        }

        /// <summary>
        /// Reads a <see langword="byte"/> array and removes it from the buffer. Byte arrays are stored as an <see cref="int"/> for the length followed by the bytes making up the byte array.
        /// </summary>
        /// <returns></returns>
        public byte[] ReadByteArray()
        {
            lock (_lock)
            {
                int length = ReadUShort();
                if (length == 0)
                {
                    //Log.GlobalDebug($"Read empty byte array.");
                    return new byte[0];
                }
                if (length > DataLength)
                {
                    //Log.GlobalWarning($"Read a byte array with a broken size. Read: {length}, Actual: {_workingSetData.Length}");
                    length = Math.Min(length, DataLength);
                }
                return Read(length);
            }
        }

        /// <summary>
        /// Reads a byte array with a size marker of <see langword="long"/>.
        /// </summary>
        /// <returns></returns>
        public byte[] ReadLongByteArray()
        {
            lock (_lock)
            {
                long length = ReadLong();
                if (length == 0)
                {
                    //Log.GlobalDebug($"Read empty byte array.");
                    return new byte[0];
                }
                if (length > DataLength)
                {
                    //Log.GlobalWarning($"Read a byte array with a broken size. Read: {length}, Actual: {_workingSetData.Length}");
                    length = Math.Min(length, DataLength);
                }
                return Read(length);
            }
        }

        /// <summary>
        /// Reads a <see cref="IByteSerializable"/> from the buffer.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <returns></returns>
        public T ReadPacketSerialized<T>() where T : IByteSerializable
        {
            lock (_lock)
            {
                IByteSerializable serializable = (IByteSerializable)Activator.CreateInstance(typeof(T));
                int length = ReadInt();
                byte[] read = Read(length);
                int bytesUsed = serializable.Deserialize(read).ReadBytes;
                return (T)serializable;
            }
        }

        /// <summary>
        /// Reads a <see cref="TypeWrapper{T}"/> from the buffer. <typeparamref name="TFinal"/> is the final type that this method returns, and <typeparamref name="TWrapper"/> is the <see cref="TypeWrapper{T}"/> which has a generic argument of <typeparamref name="TFinal"/>. The <see cref="TypeWrapper{T}"/> does not need to be registered in <see cref="NetworkManager.TypeToTypeWrapper"/>. if it is, you can use <see cref="ReadWrapper{T}()"/>.
        /// </summary>
        /// <typeparam name="TWrapper"></typeparam>
        /// <typeparam name="TFinal"></typeparam>
        /// <returns></returns>
        public TFinal ReadWrapper<TWrapper, TFinal>() where TWrapper : TypeWrapper<TFinal>
        {
            lock (_lock)
            {
                byte[] bytes = ReadByteArray();
                TypeWrapper<TFinal> wrapper = (TypeWrapper<TFinal>)Activator.CreateInstance(typeof(TWrapper));
                ValueTuple<TFinal, int> result = wrapper.Deserialize(bytes);
                return result.Item1;
            }
        }

        /// <summary>
        /// Reads a <see cref="TypeWrapper{T}"/> that has been registered in <see cref="NetworkManager.TypeToTypeWrapper"/>.
        /// </summary>
        /// <typeparam name="TFinal"></typeparam>
        /// <returns></returns>
        /// <exception cref="InvalidOperationException"></exception>
        public TFinal ReadWrapper<TFinal>()
        {
            lock (_lock)
            {
                Type type = typeof(TFinal);
                if (!NetworkManager.TypeToTypeWrapper.ContainsKey(type))
                {
                    throw new InvalidOperationException("No type wrapper for type: " + type.FullName);
                }
                byte[] bytes = ReadByteArray();
                object typeWrapper = Activator.CreateInstance(NetworkManager.TypeToTypeWrapper[type]);
                ITypeWrapper wrapper = (ITypeWrapper)typeWrapper;
                ValueTuple<TFinal, int> result = ((TFinal, int))wrapper.DeserializeRaw(bytes);
                return result.Item1;
            }
        }

        /// <summary>
        /// Reads a <see cref="Packet"/> from the buffer. Note that the <see cref="PacketHeader"/> <b>should be intact</b>, as it is read. If the read <see cref="PacketHeader.Type"/> does not match the <see cref="Packet.Type"/> of the passed in type <typeparamref name="T"/>, a <see cref="NetworkConversionException"/> is thrown.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <returns></returns>
        /// <exception cref="NetworkConversionException"></exception>
        public T ReadPacket<T>() where T : Packet
        {
            lock (_lock)
            {
                byte[] headerBytes = Read(PacketHeader.HeaderLength);
                PacketHeader header = PacketHeader.GetHeader(headerBytes);
                byte[] fullPacket = headerBytes.FastConcat(Read(header.Size - PacketHeader.HeaderLength));
                T obj = (T)Activator.CreateInstance(typeof(T));
                if (header.Type != obj.Type)
                {
                    throw new NetworkConversionException($"Illegal packet type. Expected {obj.Type}, Got {header.Type}.");
                }
                obj.Deserialize(fullPacket);
                return obj;
            }
        }

        /// <summary>
        /// Reads a <see cref="Guid"/> from the buffer.
        /// </summary>
        /// <returns></returns>
        public Guid ReadGuid()
        {
            lock (_lock)
            {
                byte[] result = Read(16);
                return new Guid(result);
            }
        }

        /// <summary>
        /// Reads a <see cref="byte"/> from the buffer and removes it.
        /// </summary>
        /// <returns></returns>
        public byte ReadByte()
        {
            lock (_lock)
            {
                byte result = Read(1)[0];
                return result;
            }
        }

        /// <summary>
        /// Reads a <see cref="sbyte"/> from the buffer and removes it.
        /// </summary>
        /// <returns></returns>
        public sbyte ReadSByte()
        {
            lock (_lock)
            {
                sbyte result = Convert.ToSByte(ReadByte());
                return result;
            }
        }

        /// <summary>
        /// Reads a <see cref="ulong"/> from the buffer and removes it.
        /// </summary>
        /// <returns></returns>
        public ulong ReadULong()
        {
            lock (_lock)
            {
                int sizeToRemove = sizeof(ulong);
                ulong result = BitConverter.ToUInt64(Read(sizeToRemove), 0);
                return (ulong)IPAddress.NetworkToHostOrder((long)result);
            }
        }

        /// <summary>
        /// Reads a <see cref="uint"/> from the buffer and removes it.
        /// </summary>
        /// <returns></returns>
        public uint ReadUInt()
        {
            lock (_lock)
            {
                int sizeToRemove = sizeof(uint);
                uint result = BitConverter.ToUInt32(Read(sizeToRemove), 0);
                return (uint)IPAddress.NetworkToHostOrder((int)result);
            }
        }

        /// <summary>
        /// Reads a <see cref="ushort"/> from the buffer and removes it.
        /// </summary>
        /// <returns></returns>
        public ushort ReadUShort()
        {
            lock (_lock)
            {
                int sizeToRemove = sizeof(ushort);
                ushort result = BitConverter.ToUInt16(Read(sizeToRemove), 0);
                return (ushort)IPAddress.NetworkToHostOrder((short)result);
            }
        }

        /// <summary>
        /// Reads a <see cref="long"/> from the buffer and removes it.
        /// </summary>
        /// <returns></returns>
        public long ReadLong()
        {
            lock (_lock)
            {
                int sizeToRemove = sizeof(long);
                long result = BitConverter.ToInt64(Read(sizeToRemove), 0);
                return IPAddress.NetworkToHostOrder(result);
            }
        }

        /// <summary>
        /// Reads a <see cref="int"/> from the buffer and removes it.
        /// </summary>
        /// <returns></returns>
        public int ReadInt()
        {
            lock (_lock)
            {
                int sizeToRemove = sizeof(int);
                int result = BitConverter.ToInt32(Read(sizeToRemove), 0);
                int networkResult = IPAddress.NetworkToHostOrder(result);
                return networkResult;
            }
        }

        /// <summary>
        /// Reads a <see cref="short"/> from the buffer and removes it.
        /// </summary>
        /// <returns></returns>
        public short ReadShort()
        {
            lock (_lock)
            {
                int sizeToRemove = sizeof(short);
                short result = BitConverter.ToInt16(Read(sizeToRemove), 0);
                return IPAddress.NetworkToHostOrder(result);
            }
        }

        /// <summary>
        /// Reads a <see cref="float"/> from the buffer and removes it.
        /// </summary>
        /// <returns></returns>
        public float ReadFloat()
        {
            lock (_lock)
            {
                int sizeToRemove = sizeof(float);
                float result = BitConverter.ToSingle(Read(sizeToRemove), 0);
                return result;
            }
        }

        /// <summary>
        /// Reads a <see cref="double"/> from the buffer and removes it.
        /// </summary>
        /// <returns></returns>
        public double ReadDouble()
        {
            lock (_lock)
            {
                int sizeToRemove = sizeof(double);
                double result = BitConverter.ToDouble(Read(sizeToRemove), 0);
                return result;
            }
        }

        /// <summary>
        /// Reads a <see cref="string"/> from the buffer and removes it. This method uses <see cref="ReadByteArray"/> to retrieve the <see cref="Encoding.UTF32"/> encoded string.
        /// </summary>
        /// <returns></returns>
        public string ReadString()
        {
            lock (_lock)
            {
                byte[] stringBuff = ReadByteArray();
                if (stringBuff.Length == 0)
                {
                    return "";
                }
                List<char> cChars = Encoding.UTF32.GetChars(stringBuff).ToList();
                string result = new string(cChars.ToArray());
                //Log.GlobalDebug(result);
                return result;
            }
        }

        /// <summary>
        /// Reads a <see cref="bool"/> from the buffer and removes it. You should use the <see cref="FlagsAttribute"/> on an <see cref="Enum"/> if you are trying to serialize a large amount of <see cref="bool"/>s as a single <see cref="bool"/> is 1 <see cref="byte"/> large.
        /// </summary>
        /// <returns></returns>
        public bool ReadBool()
        {
            lock (_lock)
            {
                int sizeToRemove = sizeof(bool);
                bool result = BitConverter.ToBoolean(Read(sizeToRemove), 0);
                return result;
            }
        }
    }
}
