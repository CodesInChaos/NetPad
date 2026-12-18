using MediatR;

namespace NetPad.Plugins.OmniSharp.Features.SemanticHighlighting;

public class GetSemanticHighlightsQuery(Guid scriptId, OmniSharpSemanticHighlightRequest input)
    : OmniSharpScriptQuery<OmniSharpSemanticHighlightRequest, OmniSharpSemanticHighlightResponse?>(scriptId, input)
{
    public class Handler(AppOmniSharpServer server) : IRequestHandler<GetSemanticHighlightsQuery, OmniSharpSemanticHighlightResponse?>
    {
        public async Task<OmniSharpSemanticHighlightResponse?> Handle(GetSemanticHighlightsQuery request, CancellationToken cancellationToken)
        {
            var omniSharpRequest = request.Input;

            omniSharpRequest.FileName = server.Project.UserProgramFilePath;
            omniSharpRequest.Range = server.ToOmniSharp(omniSharpRequest.Range);

            var response = await server.OmniSharpServer.SendAsync<OmniSharpSemanticHighlightResponse>(omniSharpRequest, cancellationToken);

            if (response?.Spans != null && server.LoadedCode != null)
            {
                response.Spans = response.Spans
                    .Where(s => !server.TouchesLoadedCode(s.StartLine, s.StartColumn, s.EndLine, s.EndColumn))
                    .ToArray();

                foreach (var span in response.Spans)
                {
                    span.StartColumn = server.EditorColumnOf(span.StartLine, span.StartColumn);
                    span.EndColumn = server.EditorColumnOf(span.EndLine, span.EndColumn);
                }
            }

            return response;
        }
    }
}
