using MediatR;

namespace NetPad.Plugins.OmniSharp.Features.FindImplementations;

public class FindImplementationsQuery(Guid scriptId, OmniSharpFindImplementationsRequest omniSharpRequest)
    : OmniSharpScriptQuery<OmniSharpFindImplementationsRequest, OmniSharpQuickFixResponse?>(scriptId, omniSharpRequest)
{
    public class Handler(AppOmniSharpServer server) : IRequestHandler<FindImplementationsQuery, OmniSharpQuickFixResponse?>
    {
        public async Task<OmniSharpQuickFixResponse?> Handle(FindImplementationsQuery request, CancellationToken cancellationToken)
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
