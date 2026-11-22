using Photino.NET;
using System.Drawing;
using System.Runtime.InteropServices;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using XYVR.UI.Backend;
using Photino.NET.Server;
using XYVR.Core;
using XYVR.Scaffold;

namespace XYVR.UI.Photino
{
    // Based on https://github.com/tryphotino/photino.Samples/blob/master/Photino.HelloPhotino.StaticFileServer/Program.cs
    class Program
    {
        private const string LoadBearingSpace = " "; // This space is load-bearing, it makes the icon work in Windows 11 ¯\_(ツ)_/¯
        
        private static JsonSerializerSettings _serializer = null!;
        private static PhotinoWindow _window = null!;
        private static AppLifecycle _appLifecycle = null!;
        
        private static double Width = new ReactAppPreferences().windowWidth;
        private static double Height = new ReactAppPreferences().windowHeight;
        private static double Top = new ReactAppPreferences().windowTop;
        private static double Left = new ReactAppPreferences().windowLeft;

        [STAThread]
        static void Main(string[] args)
        {
            try
            {
                _serializer = BFFUtils.NewSerializer();
            
                var appLifecycle = new AppLifecycle(DispatchFn, DispatchAsyncFn);
                _appLifecycle = appLifecycle;
                _appLifecycle.WhenApplicationStarts(args);
            
                // Window title declared here for visibility
                var windowTitle = $"XYVR{LoadBearingSpace}";
            
                PhotinoServer
                    .CreateStaticFileServer(args, out string baseUrl)
                    .RunAsync();

                _window = new PhotinoWindow()
                    .SetLogVerbosity(0)
                    .SetTitle(windowTitle)
                    // Resize to a percentage of the main monitor work area
                    .SetUseOsDefaultSize(false)
                    .SetSize(new Size((int)Width, (int)Height))
                    .SetLocation(new Point((int)Left, (int)Top))
                    .Center()
                    // Users can resize windows by default.
                    // Let's make this one fixed instead.
                    // .SetResizable(false)
                    .RegisterWebMessageReceivedHandler((sender, message__sensitive) =>
                    {
                        if (sender == null) throw new InvalidOperationException("Got null sender");

                        var window = (PhotinoWindow)sender;
                        Task.Run(async () =>
                        {
                            try
                            {
                                await HandleMessage(window, message__sensitive);
                            }
                            catch (Exception e)
                            {
                                XYVRLogging.ErrorWriteLine(typeof(Program), e);
                                throw;
                            }
                        });
                    })
                    .RegisterCustomSchemeHandler("thumbcache", (object sender, string scheme, string url, out string contentType) =>
                    {
                        var task = Task.Run(async () =>
                        {
                            try
                            {
                                var thumbnailHash = url.Substring("thumbcache://".Length);
                                if (VRChatThumbnailCache.ContainsPathTraversalElements(thumbnailHash))
                                {
                                    XYVRLogging.ErrorWriteLine(typeof(Program), "Hash suspiciously contains path traversal elements. We will return not found instead.");

                                    return null;
                                }

                                var thumbnailData = await _appLifecycle.LiveBff.GetThumbnailBytesOrNull(thumbnailHash);
                                if (thumbnailData == null)
                                {
                                    return null;
                                }
                        
                                return new MemoryStream(thumbnailData);
                            }
                            catch (Exception e)
                            {
                                XYVRLogging.ErrorWriteLine(typeof(Program), e);
                                throw;
                            }
                        });
                        task.Wait();

                        var result = task.Result;
                        contentType = result != null ? "image/png" : "text/plain";

                        return result;
                    })
                    .RegisterCustomSchemeHandler("individualprofile", (object sender, string scheme, string url, out string contentType) =>
                    {
                        var task = Task.Run(async () =>
                        {
                            try
                            {
                                var individualGuid = url.Substring("individualprofile://".Length);
                                if (VRChatThumbnailCache.ContainsPathTraversalElements(individualGuid))
                                {
                                    XYVRLogging.ErrorWriteLine(typeof(Program), "URL suspiciously contains path traversal elements. We will return not found instead.");

                                    return null;
                                }

                                var data = await _appLifecycle.ProfileIllustrationRepository.GetOrNull(individualGuid);
                                if (data == null)
                                {
                                    return null;
                                }
                        
                                return data;
                            }
                            catch (Exception e)
                            {
                                XYVRLogging.ErrorWriteLine(typeof(Program), e);
                                throw;
                            }
                        });
                        task.Wait();

                        var result = task.Result;
                        contentType = result != null ? result.type : "text/plain";

                        return result != null ? new MemoryStream(result.data) : null;
                    });

                _window.SetIconFile(RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "favicon.ico" : "icon.png");

                // WebKitGTK caches index.html heuristically, which made it keep loading a stale frontend bundle after a rebuild.
                // Including the build time in the URL makes the cached copy unusable when the application changes.
                var buildStamp = File.GetLastWriteTimeUtc(typeof(Program).Assembly.Location).Ticks;
                _window.Load($"{baseUrl}/index.html?build={buildStamp}");
                
                _appLifecycle.WhenWindowLoaded(SendEventToReact).Wait();
                _appLifecycle.PreferencesBff.EditPrefs(preferences =>
                {
                    Width = preferences.windowWidth;
                    Height = preferences.windowHeight;
                    Top = preferences.windowTop;
                    Left = preferences.windowLeft;
                    return preferences;
                }).Wait();
                _window
                    .SetSize(new Size((int)Width, (int)Height))
                    // This isn't working
                    .MoveTo((int)Left, (int)Top, false);

                _window.WindowLocationChangedHandler += (sender, location) =>
                {
                    Top = location.Y;
                    Left = location.X;
                };
                _window.RegisterSizeChangedHandler((sender, size) =>
                {
                    Width = _window.Size.Width;
                    Height = _window.Size.Height;
                });
            
                // Starts the application event loop
                _window.WaitForClose();

                _appLifecycle.PreferencesBff.EditPrefs(preferences => preferences with
                {
                    windowWidth = Width,
                    windowHeight = Height,
                    windowTop = Top,
                    windowLeft = Left
                }).Wait();
                appLifecycle.WhenApplicationCloses().Wait();
            }
            catch (Exception e)
            {
                XYVRLogging.ErrorWriteLine(typeof(Program), e);
                throw;
            }
        }

        private static async Task SendEventToReact(EventToSendToReact eventToSendToReact)
        {
            if (eventToSendToReact.eventType__vulnerableToInjections.Contains('\'')) throw new ArgumentException("Event type cannot contain single quotes.");
            
            var receiveMessage = new PhotinoReceiveMessage
            {
                isPhotinoMessage = true,
                isEvent = true,                
                id = eventToSendToReact.eventType__vulnerableToInjections,
                payload = JsonConvert.SerializeObject(eventToSendToReact.obj, _serializer), // Yes, this is doubly serialized. It's done this way because since all BFFs also return string, this makes things more consistent.
                isError = false
            };

            await _window.SendWebMessageAsync(JsonConvert.SerializeObject(receiveMessage, _serializer));
        }

        private static async Task HandleMessage(PhotinoWindow window, string message__sensitive)
        {
            var sendMessage__sensitive = JsonConvert.DeserializeObject<PhotinoSendMessage>(message__sensitive, _serializer)!;
            var endpoint = GetEndpointOrNull(sendMessage__sensitive.payload.endpoint);
            
            var promiseId = sendMessage__sensitive.id;
            
            if (endpoint == null)
            {
                await ReplyError(window, promiseId, "Invalid endpoint");
                return;
            }

            try
            {
                var methodInfo = endpoint.GetType().GetMethod(sendMessage__sensitive.payload.methodName);
                if (methodInfo == null)
                {
                    await ReplyError(window, promiseId, $"Method '{sendMessage__sensitive.payload.methodName}' not found");
                    return;
                }

                var parameters__sensitive = sendMessage__sensitive.payload.parameters;
                var parameterTypes = methodInfo.GetParameters();

                var convertedParameters__sensitive = new object[parameters__sensitive.Length];
                for (var i = 0; i < parameters__sensitive.Length; i++)
                {
                    if (i < parameterTypes.Length)
                    {
                        var expectedType = parameterTypes[i].ParameterType;
                        if (parameters__sensitive[i] is JToken jToken)
                            convertedParameters__sensitive[i] = jToken.ToObject(expectedType)!;
                        else if (parameters__sensitive[i].GetType() != expectedType && expectedType != typeof(object))
                            convertedParameters__sensitive[i] = Convert.ChangeType(parameters__sensitive[i], expectedType);
                        else
                            convertedParameters__sensitive[i] = parameters__sensitive[i];
                    }
                    else
                    {
                        convertedParameters__sensitive[i] = parameters__sensitive[i];
                    }
                }

                var result = methodInfo.Invoke(endpoint, convertedParameters__sensitive);

                if (result is Task task)
                {
                    await task;

                    if (task.GetType().IsGenericType)
                    {
                        var property = task.GetType().GetProperty("Result");
                        var taskResult = property?.GetValue(task);
                        await ReplySuccess(window, promiseId, taskResult?.ToString() ?? null);
                    }
                    else
                    {
                        await ReplySuccess(window, promiseId, null);
                    }
                }
                else
                {
                    await ReplySuccess(window, promiseId, result?.ToString() ?? null);
                }
            }
            catch (Exception ex)
            {
                await ReplyError(window, promiseId, ex.Message);
            }
        }

        private static async Task ReplySuccess(PhotinoWindow window, string sendMessageId, string? result)
        {
            var receiveMessage = new PhotinoReceiveMessage
            {
                isPhotinoMessage = true,
                isEvent = false,
                id = sendMessageId,
                payload = result,
                isError = false
            };

            await window.SendWebMessageAsync(JsonConvert.SerializeObject(receiveMessage, _serializer));
        }


        private static async Task ReplyError(PhotinoWindow window, string promiseId, string invalidEndpoint)
        {
            var receiveMessage = new PhotinoReceiveMessage
            {
                isPhotinoMessage = true,
                isEvent = false,
                id = promiseId,
                payload = invalidEndpoint,
                isError = true
            };
            
            await window.SendWebMessageAsync(JsonConvert.SerializeObject(receiveMessage, _serializer));
        }

        private static object? GetEndpointOrNull(string payloadEndpoint)
        {
            return payloadEndpoint switch
            {
                "appApi" => _appLifecycle.AppBff,
                "dataCollectionApi" => _appLifecycle.DataCollectionBff,
                "preferencesApi" => _appLifecycle.PreferencesBff,
                "liveApi" => _appLifecycle.LiveBff,
                _ => null
            };
        }

        private static void DispatchFn(Action action)
        {
            action();
        }

        private static async Task DispatchAsyncFn(Func<Task> asyncFn)
        {
            await asyncFn();
        }
    }
}
