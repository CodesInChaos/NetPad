using MediatR;

namespace NetPad.Plugins.OmniSharp.Features.Completion;

public class GetCompletionsQuery(Guid scriptId, OmniSharpCompletionRequest omniSharpRequest)
    : OmniSharpScriptQuery<OmniSharpCompletionRequest, OmniSharpCompletionResponse?>(scriptId, omniSharpRequest)
{
    public class Handler(AppOmniSharpServer server) : IRequestHandler<GetCompletionsQuery, OmniSharpCompletionResponse?>
    {
        public async Task<OmniSharpCompletionResponse?> Handle(GetCompletionsQuery request, CancellationToken cancellationToken)
        {
            var omniSharpRequest = request.Input;

            omniSharpRequest.FileName = server.Project.UserProgramFilePath;

            // The editor has a #load directive there, not what OmniSharp has
            if (!server.TryMoveToOmniSharp(omniSharpRequest))
            {
                return null;
            }

            var response = await server.OmniSharpServer.SendAsync<OmniSharpCompletionResponse>(omniSharpRequest, cancellationToken);

            foreach (var item in response?.Items ?? [])
            {
                server.MoveToEditor(item);
            }

            return response;
        }
    }
}
