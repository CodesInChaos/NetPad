using MediatR;
using OmniSharp.Models.V2;

namespace NetPad.Plugins.OmniSharp.Features.InlayHinting;

public class GetInlayHintsQuery(Guid scriptId, OmniSharpInlayHintRequest input)
    : OmniSharpScriptQuery<OmniSharpInlayHintRequest, OmniSharpInlayHintResponse?>(scriptId, input)
{
    public class Handler(AppOmniSharpServer server) : IRequestHandler<GetInlayHintsQuery, OmniSharpInlayHintResponse?>
    {
        public async Task<OmniSharpInlayHintResponse?> Handle(GetInlayHintsQuery request, CancellationToken cancellationToken)
        {
            var omniSharpRequest = request.Input;

            if (omniSharpRequest.Location == null)
            {
                return null;
            }

            omniSharpRequest.Location = new Location
            {
                FileName = server.Project.UserProgramFilePath,
                Range = server.ToOmniSharp(new OmniSharpRange
                {
                    Start = omniSharpRequest.Location.Range.Start,
                    End = omniSharpRequest.Location.Range.End
                })
            };

            var response = await server.OmniSharpServer.SendAsync<OmniSharpInlayHintResponse>(omniSharpRequest, cancellationToken);

            if (response?.InlayHints != null && server.LoadedCode != null)
            {
                response.InlayHints = response.InlayHints
                    .Where(h => !server.IsLoadedCode(h.Position.Line, h.Position.Column))
                    .Select(h => h with
                    {
                        Position = server.ToEditor(h.Position),
                        TextEdits = server.WithoutLoadedCode(h.TextEdits)
                    })
                    .ToList();
            }

            return response;
        }
    }
}
