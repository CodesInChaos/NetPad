using MediatR;
using OmniSharp.Models.Diagnostics;

namespace NetPad.Plugins.OmniSharp.Features.CodeChecking;

public class CheckCodeQuery(Guid scriptId, OmniSharpCodeCheckRequest input)
    : OmniSharpScriptQuery<OmniSharpCodeCheckRequest, OmniSharpQuickFixResponse?>(scriptId, input)
{
    public class Handler(AppOmniSharpServer server) : IRequestHandler<CheckCodeQuery, OmniSharpQuickFixResponse?>
    {
        public async Task<OmniSharpQuickFixResponse?> Handle(CheckCodeQuery request, CancellationToken cancellationToken)
        {
            var omniSharpRequest = request.Input;

            omniSharpRequest.FileName = server.Project.UserProgramFilePath;

            // As diagnostics, which say how severe they are, for what is found in loaded code
            var response = await server.OmniSharpServer.SendAsync<DiagnosticResult>(omniSharpRequest, cancellationToken);

            return response == null
                ? null
                : new OmniSharpQuickFixResponse(server.WithLoadedCodeErrorsOnTheirLine(response.QuickFixes ?? []));
        }
    }
}
