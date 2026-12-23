// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.Messaging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Microsoft.VisualStudio.Web.CodeGeneration.Tools
{
    internal class ScaffoldingServer : IDisposable, IMessageSender
    {
        private static readonly string HostId = typeof(ScaffoldingServer).GetTypeInfo().Assembly.GetName().Name;

        private TcpListener _server;
        private Socket _socket;
        private BinaryWriter _writer;
        private ILogger _logger;
        private Thread _readerThread;
        private readonly object _shutdownLock = new object();
        private volatile bool _listenerStopped;
        private bool _stopRequested;

        public static ScaffoldingServer Listen(ILogger logger)
        {
            TcpListener server = new TcpListener(new IPEndPoint(IPAddress.Loopback, 0));
            server.Start();

            return new ScaffoldingServer(server, logger);
        }

        internal ScaffoldingServer(TcpListener server, ILogger logger)
        {
            _server = server;
            Port = ((IPEndPoint)_server.LocalEndpoint).Port;
            _logger = logger;
        }

        public int Port { get; }
        public bool TerminateSessionRequested { get; private set; }

        public ISet<IMessageHandler> MessageHandlers { get; private set; }

        public void Accept()
        {
            var listener = _server.Server;
            _readerThread = new Thread(() =>
            {
                Socket socket;
                try
                {
                    socket = listener.Accept();
                }
                catch (Exception ex) when (ex is SocketException || ex is ObjectDisposedException)
                {
                    if (!_listenerStopped)
                    {
                        _logger.LogMessage(ex.Message, LogMessageLevel.Error);
                    }
                    return;
                }

                using var connection = socket;
                NetworkStream stream;
                lock (_shutdownLock)
                {
                    if (disposedValue)
                    {
                        return;
                    }
                    stream = new NetworkStream(socket);
                    _socket = socket;
                    if (_stopRequested)
                    {
                        StopListening();
                    }
                }

                using (stream)
                using (var writer = new BinaryWriter(stream))
                using (var reader = new BinaryReader(stream))
                {
                    _writer = writer;
                    ReadMessages(socket, reader);
                }
            })
            { IsBackground = true };

            _readerThread.Start();
        }

        public bool Send(Message message)
        {
            lock (_writer)
            {
                try
                {
                    if (message.MessageType == MessageTypes.Terminate.Value)
                    {
                        TerminateSessionRequested = true;
                    }
                    _writer.Write(JsonConvert.SerializeObject(message));
                }
                catch (Exception ex)
                {
                    _logger.LogMessage(ex.Message, LogMessageLevel.Error);
                    throw;
                }
            }
            return true;
        }

        public Message CreateMessage(MessageType messageType, object payload, int protocolVersion)
        {
            if (messageType == null)
            {
                throw new ArgumentNullException(nameof(messageType));
            }

            return new Message()
            {
                MessageType = messageType.Value,
                HostId = HostId,
                Payload = payload == null ? null : JToken.FromObject(payload),
                ProtocolVersion = protocolVersion
            };
        }

        public void AddHandler(IMessageHandler handler)
        {
            if (MessageHandlers == null)
            {
                MessageHandlers = new HashSet<IMessageHandler>();
            }
            if (!MessageHandlers.Contains(handler))
            {
                MessageHandlers.Add(handler);
            }
        }

        public void WaitForExit(TimeSpan timeout)
        {
            StopListening();
            if (_readerThread != null && !_readerThread.Join(timeout))
            {
                _logger.LogMessage("Timed out waiting for scaffolding messages to finish.", LogMessageLevel.Warning);
            }
        }

        private void StopListening(bool preserveQueuedConnections = true)
        {
            lock (_shutdownLock)
            {
                if (!_listenerStopped)
                {
                    _stopRequested = true;
                    if (preserveQueuedConnections && _socket == null && _server.Server.IsBound && _server.Pending())
                    {
                        return;
                    }

                    _listenerStopped = true;
                    _server.Stop();
                }
            }
        }

        private void ReadMessages(Socket socket, BinaryReader reader)
        {
            Span<byte> frameStart = stackalloc byte[1];
            while (true)
            {
                string rawMessage;
                try
                {
                    // ReadString cannot distinguish EOF before a frame from EOF inside one.
                    if (socket.Receive(frameStart, SocketFlags.Peek) == 0)
                    {
                        break;
                    }

                    rawMessage = reader.ReadString();
                }
                catch (EndOfStreamException ex)
                {
                    _logger.LogMessage($"Incomplete scaffolding message: {ex.Message}", LogMessageLevel.Warning);
                    break;
                }
                catch (FormatException ex)
                {
                    _logger.LogMessage($"Invalid scaffolding message length: {ex.Message}", LogMessageLevel.Warning);
                    break;
                }
                catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException)
                {
                    _logger.LogMessage(ex.Message, LogMessageLevel.Warning);
                    break;
                }

                try
                {
                    var message = JsonConvert.DeserializeObject<Message>(rawMessage);
                    if (ShouldStopListening(message))
                    {
                        break;
                    }

                    if (MessageHandlers != null)
                    {
                        foreach (var handler in MessageHandlers)
                        {
                            if (handler.HandleMessage(this, message))
                            {
                                break;
                            }
                        }
                        // No handler could handle the message.
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogMessage(ex.Message, LogMessageLevel.Warning);
                    if (!TerminateSessionRequested)
                    {
                        continue;
                    }
                    break;
                }
            }
        }

        private bool ShouldStopListening(Message message)
        {
            if (message.MessageType == MessageTypes.Scaffolding_Completed.Value)
            {
                return true;
            }

            return false;
        }

        private bool disposedValue = false; // To detect redundant calls


        protected virtual void Dispose(bool disposing)
        {
            lock (_shutdownLock)
            {
                if (!disposedValue)
                {
                    if (disposing)
                    {
                        StopListening(preserveQueuedConnections: false);
                        _socket?.Dispose();
                    }
                    disposedValue = true;
                }
            }
        }
        public void Dispose()
        {
            Dispose(true);
        }
    }
}
