using Newtonsoft.Json.Linq;
using ArcMcp.Core.Results;
using ArcMcp.Core.Session;
using ArcMcp.Core.Tools;

namespace ArcMcp.Tools.Meta;

[ToolSafety(true, false)]
public class SayHelloTool : ICortexTool
{
    public string Name => "say_hello";
    public string Category => "Meta";
    public bool RequiresDocument => false;
    public bool IsDynamic => false;
    public string Description => "Say Hello";
    public CortexResult<object> Execute(JObject input, CortexSession session)
    {
        var message = input["message"]?.ToString() ?? "Hello from ArcMcp!";

        return CortexResult<object>.Ok(new
        {
            message,
            locale = session.DetectedLocale,
            toolCount = "ArcMcp is running"
        });
    }
}
