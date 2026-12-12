using System.Text.Json.Nodes;
using System.Threading.Channels;
using CyreneClassIslandConnector.Grpc;
using Grpc.Core;

namespace CyreneClassIslandConnector.Services;

/// <summary>
/// gRPC 通道的具体实现（基于 Grpc.Core 原生服务端）。
/// </summary>
public sealed partial class GrpcHost
{
    private static GrpcHost? TryStartCore(
        int startPort,
        int range,
        CCICRouter router,
        string instanceId,
        CCICRuntime runtime,
        out int port,
        out string error)
    {
        var service = new CCICGrpcService(router, instanceId, runtime);

        for (var offset = 0; offset <= range; offset++)
        {
            var candidate = startPort + offset;
            if (candidate > 65535)
            {
                break;
            }

            Server? server = null;
            try
            {
                server = new Server
                {
                    Services = { global::CyreneClassIslandConnector.Grpc.CCIC.BindService(service) },
                    Ports = { new ServerPort("127.0.0.1", candidate, ServerCredentials.Insecure) }
                };
                server.Start();

                port = candidate;
                error = "";
                var captured = server;
                return new GrpcHost(() =>
                {
                    try
                    {
                        captured.ShutdownAsync().Wait(TimeSpan.FromSeconds(2));
                    }
                    catch
                    {
                        // ignore
                    }
                });
            }
            catch (Exception ex)
            {
                try
                {
                    server?.ShutdownAsync().Wait(TimeSpan.FromMilliseconds(200));
                }
                catch
                {
                    // ignore
                }

                System.Diagnostics.Debug.WriteLine($"[CCIC] gRPC 端口 {candidate} 不可用：{ex.Message}");
            }
        }

        port = -1;
        error = $"无法在 {startPort}-{startPort + range} 范围内绑定 gRPC 端口。";
        return null;
    }

    private sealed class CCICGrpcService : global::CyreneClassIslandConnector.Grpc.CCIC.CCICBase
    {
        private readonly CCICRouter _router;
        private readonly string _instanceId;
        private readonly CCICRuntime _runtime;

        public CCICGrpcService(CCICRouter router, string instanceId, CCICRuntime runtime)
        {
            _router = router;
            _instanceId = instanceId;
            _runtime = runtime;
        }

        public override async Task<PingReply> Ping(PingRequest request, ServerCallContext context)
        {
            var client = CCICClientIds.Normalize(request.Client);
            var response = await _router.HandleAsync(null, "ping", null, client).ConfigureAwait(false);
            var result = response["result"];
            return new PingReply
            {
                Server = Str(result, "server"),
                Protocol = Int(result, "protocol"),
                ServerTime = Str(result, "serverTime"),
                State = Str(result, "state"),
                InstanceId = _instanceId
            };
        }

        public override async Task<TodayLessonsReply> GetTodayLessons(Empty request, ServerCallContext context)
        {
            var response = await _router.HandleAsync(null, "getTodayLessons", null, "grpc").ConfigureAwait(false);
            var result = response["result"];
            var reply = new TodayLessonsReply
            {
                Date = Str(result, "date"),
                Available = Bool(result, "available"),
                PlanName = Str(result, "planName"),
                Reason = Str(result, "reason")
            };

            if (result?["lessons"] is JsonArray lessons)
            {
                foreach (var node in lessons)
                {
                    if (node == null)
                    {
                        continue;
                    }

                    reply.Lessons.Add(new Lesson
                    {
                        Index = Int(node, "index"),
                        Subject = Str(node, "subject"),
                        Teacher = Str(node, "teacher"),
                        StartAt = Str(node, "startAt"),
                        EndAt = Str(node, "endAt"),
                        IsCurrent = Bool(node, "isCurrent"),
                        IsPast = Bool(node, "isPast"),
                        DurationMinutes = Int(node, "durationMinutes")
                    });
                }
            }

            return reply;
        }

        public override async Task<CurrentLessonReply> GetCurrent(Empty request, ServerCallContext context)
        {
            var response = await _router.HandleAsync(null, "getCurrent", null, "grpc").ConfigureAwait(false);
            var result = response["result"];
            return new CurrentLessonReply
            {
                State = Str(result, "state"),
                Subject = Str(result, "subject"),
                Teacher = Str(result, "teacher"),
                StartAt = Str(result, "startAt"),
                EndAt = Str(result, "endAt"),
                LeftSeconds = Int(result, "leftSeconds"),
                LessonIndex = Int(result, "lessonIndex"),
                Reason = Str(result, "reason")
            };
        }

        public override async Task<NotifyReply> Notify(NotifyRequest request, ServerCallContext context)
        {
            var parameters = new JsonObject
            {
                ["title"] = request.Title,
                ["titleDuration"] = request.TitleDuration,
                ["content"] = request.Content,
                ["contentDuration"] = request.ContentDuration,
                ["speech"] = request.Speech,
                ["emphasize"] = request.Emphasize,
                ["topmost"] = request.Topmost,
                ["source"] = request.Source,
                ["wait"] = request.Wait
            };

            var response = await _router
                .HandleAsync(null, "notify", parameters, CCICClientIds.Normalize(request.Source))
                .ConfigureAwait(false);

            if (response["ok"]?.GetValue<bool>() == true)
            {
                var result = response["result"];
                return new NotifyReply
                {
                    NotificationId = Str(result, "notificationId"),
                    Accepted = Bool(result, "accepted"),
                    Finished = Bool(result, "finished"),
                    TitleDuration = Int(result, "titleDuration"),
                    ContentDuration = Int(result, "contentDuration")
                };
            }

            throw new RpcException(new Status(StatusCode.FailedPrecondition,
                Str(response["error"], "message")));
        }

        public override async Task<BroadcastReply> Broadcast(BroadcastRequest request, ServerCallContext context)
        {
            var parameters = new JsonObject { ["signal"] = request.Signal };
            var response = await _router.HandleAsync(null, "broadcast", parameters, "grpc").ConfigureAwait(false);
            if (response["ok"]?.GetValue<bool>() == true)
            {
                var result = response["result"];
                return new BroadcastReply
                {
                    Signal = Str(result, "signal"),
                    Delivered = Bool(result, "delivered")
                };
            }

            throw new RpcException(new Status(StatusCode.FailedPrecondition,
                Str(response["error"], "message")));
        }

        public override async Task<StatusReply> GetStatus(Empty request, ServerCallContext context)
        {
            await Task.CompletedTask.ConfigureAwait(false);
            return new StatusReply { Json = _runtime.BuildStatusJson().ToJsonString() };
        }

        public override async Task SubscribeEvents(
            SubscribeRequest request,
            IServerStreamWriter<EventMessage> responseStream,
            ServerCallContext context)
        {
            var channel = System.Threading.Channels.Channel.CreateUnbounded<EventMessage>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });

            void Handler(string message)
            {
                try
                {
                    var node = JsonNode.Parse(message);
                    if (node == null)
                    {
                        return;
                    }

                    channel.Writer.TryWrite(new EventMessage
                    {
                        Event = Str(node, "event"),
                        DataJson = node["data"]?.ToJsonString() ?? "",
                        Time = DateTime.Now.ToString("HH:mm:ss")
                    });
                }
                catch
                {
                    // 忽略无法解析的事件
                }
            }

            _runtime.EventRaised += Handler;
            try
            {
                await foreach (var message in channel.Reader.ReadAllAsync(context.CancellationToken).ConfigureAwait(false))
                {
                    await responseStream.WriteAsync(message).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // 客户端断开
            }
            finally
            {
                _runtime.EventRaised -= Handler;
            }
        }

        private static string Str(JsonNode? node, string name)
        {
            try
            {
                return node?[name]?.GetValue<string>() ?? "";
            }
            catch
            {
                return "";
            }
        }

        private static int Int(JsonNode? node, string name)
        {
            try
            {
                return node?[name] != null ? node[name]!.GetValue<int>() : 0;
            }
            catch
            {
                return 0;
            }
        }

        private static bool Bool(JsonNode? node, string name)
        {
            try
            {
                return node?[name] != null && node[name]!.GetValue<bool>();
            }
            catch
            {
                return false;
            }
        }
    }
}
