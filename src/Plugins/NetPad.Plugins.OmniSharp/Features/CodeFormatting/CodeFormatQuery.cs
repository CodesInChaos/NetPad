using MediatR;

namespace NetPad.Plugins.OmniSharp.Features.CodeFormatting;

[Obsolete($"Use {nameof(FormatRangeQuery)} and {nameof(FormatAfterKeystrokeQuery)} instead")]
public class CodeFormatQuery(Guid scriptId, OmniSharpCodeFormatRequest omniSharpRequest)
    : OmniSharpScriptQuery<OmniSharpCodeFormatRequest, OmniSharpCodeFormatResponse?>(scriptId, omniSharpRequest)
{
    public class Handler(AppOmniSharpServer server) : IRequestHandler<CodeFormatQuery, OmniSharpCodeFormatResponse?>
    {
        public async Task<OmniSharpCodeFormatResponse?> Handle(CodeFormatQuery request, CancellationToken cancellationToken)
        {
            // The changes are to this buffer, which can have changed since OmniSharp last got the editor's code
            var expanded = request.Input.Buffer == null ? null : server.ExpandLoads(request.Input.Buffer);

            var response = await server.OmniSharpServer.SendAsync<OmniSharpCodeFormatResponse>(new OmniSharpCodeFormatRequest
            {
                Buffer = expanded?.Code ?? request.Input.Buffer,
                FileName = server.Project.UserProgramFilePath
            }, cancellationToken);

            if (response != null)
            {
                response.Changes = request.Input.Buffer == null
                    ? server.WithoutLoadedCode(response.Changes)
                    : expanded.WithoutLoadedCode(response.Changes);
            }

            return response;
        }
    }
}
