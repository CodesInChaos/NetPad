using MediatR;

namespace NetPad.Plugins.OmniSharp.Features.Rename;


public class RenameQuery(Guid scriptId, OmniSharpRenameRequest omniSharpRequest)
    : OmniSharpScriptQuery<OmniSharpRenameRequest, RenameResponse?>(scriptId, omniSharpRequest)
{
    public class Handler(AppOmniSharpServer server) : IRequestHandler<RenameQuery, RenameResponse?>
    {
        public async Task<RenameResponse?> Handle(RenameQuery request, CancellationToken cancellationToken)
        {
            request.Input.FileName = server.Project.UserProgramFilePath;
            server.MoveToOmniSharp(request.Input);

            var response = await server.OmniSharpServer.SendAsync<RenameResponse>(request.Input, cancellationToken);

            // A variable a loaded file declares cannot be renamed from the script: the declaration would keep its
            // name, and the script's uses of it would not
            if (response?.Changes != null && !server.TryMoveToEditor(response.Changes))
            {
                return new RenameResponse
                {
                    ErrorMessage = "This is declared in a file the script loads with #load: rename it there."
                };
            }

            return response;
        }
    }
}
