using System.Buffers;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using LanScreen.Protocol;

namespace LanScreen.Server.Core.Viewer;

public sealed class ScreenWebSocketClient : IScreenWebSocketClient
{
    private const int ReceiveBufferSize = 8 * 1024;
    private const int MaximumTextMessageSize = 4 * 1024;
    private const int MaximumBinaryMessageSize = 16 * 1024 * 1024;
    private static readonly byte[] PongMessage = JsonSerializer.SerializeToUtf8Bytes(new { type = "pong" });

    public async Task RunAsync(
        Uri streamUri,
        string token,
        IScreenStreamSink sink,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(streamUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ArgumentNullException.ThrowIfNull(sink);

        using var socket = new ClientWebSocket();
        socket.Options.CollectHttpResponseDetails = true;
        socket.Options.SetRequestHeader("Authorization", $"Bearer {token}");

        try
        {
            await socket.ConnectAsync(streamUri, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (WebSocketException exception)
        {
            throw CreateConnectionException(socket.HttpStatusCode, exception);
        }
        catch (HttpRequestException exception)
        {
            throw new RemoteStreamException(
                RemoteStreamFailure.ConnectionFailed,
                "Unable to establish the screen stream connection.",
                exception);
        }

        var receiveBuffer = ArrayPool<byte>.Shared.Rent(ReceiveBufferSize);
        try
        {
            StreamMetadata? metadata = null;
            while (true)
            {
                var message = await ReceiveMessageAsync(socket, receiveBuffer, cancellationToken).ConfigureAwait(false);
                if (message.MessageType == WebSocketMessageType.Close)
                {
                    throw new RemoteStreamException(
                        RemoteStreamFailure.UnexpectedClose,
                        "The screen stream closed unexpectedly.");
                }

                if (message.MessageType == WebSocketMessageType.Text)
                {
                    metadata = await ProcessTextMessageAsync(socket, message.Payload, metadata, sink, cancellationToken)
                        .ConfigureAwait(false);
                    continue;
                }

                if (message.MessageType != WebSocketMessageType.Binary)
                {
                    throw new RemoteStreamException(
                        RemoteStreamFailure.InvalidPacket,
                        "The screen stream sent an unsupported message type.");
                }

                if (metadata is null)
                {
                    throw new RemoteStreamException(
                        RemoteStreamFailure.InvalidMetadata,
                        "The screen stream sent video before metadata.");
                }

                VideoPacket packet;
                try
                {
                    packet = VideoPacketCodec.Decode(message.Payload);
                }
                catch (InvalidDataException exception)
                {
                    throw new RemoteStreamException(
                        RemoteStreamFailure.InvalidPacket,
                        "The screen stream sent an invalid video packet.",
                        exception);
                }

                if (packet.Width != metadata.Width || packet.Height != metadata.Height)
                {
                    throw new RemoteStreamException(
                        RemoteStreamFailure.InvalidPacket,
                        "The screen stream video dimensions do not match metadata.");
                }

                await sink.OnPacketAsync(packet, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (RemoteStreamException)
        {
            throw;
        }
        catch (WebSocketException exception)
        {
            throw new RemoteStreamException(
                RemoteStreamFailure.UnexpectedClose,
                "The screen stream connection ended unexpectedly.",
                exception);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(receiveBuffer);
        }
    }

    private static RemoteStreamException CreateConnectionException(HttpStatusCode? statusCode, Exception exception) =>
        statusCode switch
        {
            HttpStatusCode.Unauthorized => new RemoteStreamException(
                RemoteStreamFailure.AuthenticationRejected,
                "The screen stream rejected authentication.",
                exception),
            HttpStatusCode.Conflict => new RemoteStreamException(
                RemoteStreamFailure.ViewerBusy,
                "The screen stream already has a viewer.",
                exception),
            _ => new RemoteStreamException(
                RemoteStreamFailure.ConnectionFailed,
                "Unable to establish the screen stream connection.",
                exception),
        };

    private static async Task<StreamMetadata?> ProcessTextMessageAsync(
        ClientWebSocket socket,
        byte[] payload,
        StreamMetadata? metadata,
        IScreenStreamSink sink,
        CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var type)
                || type.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException("Text stream message has no type.");
            }

            if (string.Equals(type.GetString(), "metadata", StringComparison.Ordinal))
            {
                if (metadata is not null)
                {
                    throw new InvalidDataException("Screen stream metadata was sent more than once.");
                }

                var validatedMetadata = ParseMetadata(root);
                await sink.OnMetadataAsync(validatedMetadata, cancellationToken).ConfigureAwait(false);
                return validatedMetadata;
            }

            if (string.Equals(type.GetString(), "ping", StringComparison.Ordinal))
            {
                await socket.SendAsync(PongMessage, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
                return metadata;
            }

            if (metadata is null)
            {
                throw new InvalidDataException("Screen stream metadata is required before control messages.");
            }

            return metadata;
        }
        catch (JsonException exception)
        {
            throw new RemoteStreamException(
                RemoteStreamFailure.InvalidMetadata,
                "The screen stream sent invalid metadata.",
                exception);
        }
        catch (InvalidDataException exception)
        {
            throw new RemoteStreamException(
                RemoteStreamFailure.InvalidMetadata,
                "The screen stream sent invalid metadata.",
                exception);
        }
    }

    private static StreamMetadata ParseMetadata(JsonElement root)
    {
        var protocolVersion = GetRequiredInt32(root, "protocolVersion");
        var width = GetRequiredInt32(root, "width");
        var height = GetRequiredInt32(root, "height");
        var framesPerSecond = GetRequiredInt32(root, "framesPerSecond");
        var bitRate = GetRequiredInt32(root, "bitRate");
        var codec = GetRequiredString(root, "codec");

        if (protocolVersion != VideoPacketCodec.CurrentVersion)
        {
            throw new RemoteStreamException(
                RemoteStreamFailure.ProtocolMismatch,
                "The screen stream protocol version is not supported.");
        }

        if (width <= 0
            || height <= 0
            || width % 2 != 0
            || height % 2 != 0
            || framesPerSecond <= 0
            || bitRate <= 0
            || !string.Equals(codec, "video/avc", StringComparison.Ordinal))
        {
            throw new InvalidDataException("Screen stream metadata is outside the supported protocol.");
        }

        return new StreamMetadata(protocolVersion, width, height, framesPerSecond, bitRate, codec);
    }

    private static int GetRequiredInt32(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var property) || !property.TryGetInt32(out var value))
        {
            throw new InvalidDataException($"Screen stream metadata property {propertyName} is invalid.");
        }

        return value;
    }

    private static string GetRequiredString(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var property)
            || property.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(property.GetString()))
        {
            throw new InvalidDataException($"Screen stream metadata property {propertyName} is invalid.");
        }

        return property.GetString()!;
    }

    private static async Task<ReceivedMessage> ReceiveMessageAsync(
        ClientWebSocket socket,
        byte[] receiveBuffer,
        CancellationToken cancellationToken)
    {
        using var content = new MemoryStream();
        WebSocketMessageType? messageType = null;
        do
        {
            var result = await socket.ReceiveAsync(receiveBuffer.AsMemory(0, ReceiveBufferSize), cancellationToken)
                .ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return new ReceivedMessage(WebSocketMessageType.Close, Array.Empty<byte>());
            }

            messageType ??= result.MessageType;
            if (result.MessageType != messageType)
            {
                throw new RemoteStreamException(
                    RemoteStreamFailure.InvalidPacket,
                    "The screen stream sent an invalid fragmented message.");
            }

            var maximumMessageSize = result.MessageType == WebSocketMessageType.Text
                ? MaximumTextMessageSize
                : MaximumBinaryMessageSize;
            if (result.Count > maximumMessageSize - content.Length)
            {
                throw new RemoteStreamException(
                    result.MessageType == WebSocketMessageType.Text
                        ? RemoteStreamFailure.InvalidMetadata
                        : RemoteStreamFailure.InvalidPacket,
                    "The screen stream sent a message that exceeds the allowed size.");
            }

            content.Write(receiveBuffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return new ReceivedMessage(result.MessageType, content.ToArray());
            }
        }
        while (true);
    }

    private sealed record ReceivedMessage(WebSocketMessageType MessageType, byte[] Payload);
}
