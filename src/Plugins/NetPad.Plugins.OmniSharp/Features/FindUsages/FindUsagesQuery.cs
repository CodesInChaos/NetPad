using MediatR;

namespace NetPad.Plugins.OmniSharp.Features.FindUsages;

public class FindUsagesQuery(Guid scriptId, OmniSharpFindUsagesRequest input)
    : OmniSharpScriptQuery<OmniSharpFindUsagesRequest, OmniSharpQuickFixResponse?>(scriptId, input)
{
    public class Handler(AppOmniSharpServer server) : IRequestHandler<FindUsagesQuery, OmniSharpQuickFixResponse?>
    {
        public async Task<OmniSharpQuickFixResponse?> Handle(FindUsagesQuery request, CancellationToken cancellationToken)
        {
            var omniSharpRequest = request.Input;

            omniSharpRequest.FileName = server.Project.UserProgramFilePath;

            // The editor has a #load directive there, not what OmniSharp has
            if (!server.TryMoveToOmniSharp(omniSharpRequest))
            {
                return null;
            }

            var response = await server.OmniSharpServer.SendAsync<OmniSharpQuickFixResponse>(omniSharpRequest, cancellationToken);

            if (response?.QuickFixes != null)
            {
                response.QuickFixes = server.WithLoadedCodeOnItsLine(response.QuickFixes);
            }

            return response;
        }
    }
}
