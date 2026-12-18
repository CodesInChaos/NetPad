using MediatR;

namespace NetPad.Plugins.OmniSharp.Features.Completion;

public class ResolveCompletionQuery(Guid scriptId, CompletionItem completionItem)
    : OmniSharpScriptQuery<CompletionItem, OmniSharpCompletionResolveResponse?>(scriptId, completionItem)
{
    public class Handler(AppOmniSharpServer server) : IRequestHandler<ResolveCompletionQuery, OmniSharpCompletionResolveResponse?>
    {
        public async Task<OmniSharpCompletionResolveResponse?> Handle(ResolveCompletionQuery request, CancellationToken cancellationToken)
        {
            // The item as the editor has it, from completions
            var item = request.Input.ToOmniSharpCompletionItem();
            server.MoveToOmniSharp(item);

            var response = await server.OmniSharpServer.SendAsync<OmniSharpCompletionResolveResponse>(new OmniSharpCompletionResolveRequest
            {
                Item = item
            }, cancellationToken);

            if (response?.Item != null)
            {
                server.MoveToEditor(response.Item);
            }

            return response;
        }
    }
}
