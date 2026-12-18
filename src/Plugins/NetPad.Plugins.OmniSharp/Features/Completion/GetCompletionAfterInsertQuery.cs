using MediatR;

namespace NetPad.Plugins.OmniSharp.Features.Completion;

public class GetCompletionAfterInsertQuery(Guid scriptId, CompletionItem input)
    : OmniSharpScriptQuery<CompletionItem, OmniSharpCompletionAfterInsertResponse?>(scriptId, input)
{
    public class Handler(AppOmniSharpServer server) : IRequestHandler<GetCompletionAfterInsertQuery, OmniSharpCompletionAfterInsertResponse?>
    {
        public async Task<OmniSharpCompletionAfterInsertResponse?> Handle(GetCompletionAfterInsertQuery request, CancellationToken cancellationToken)
        {
            // The item as the editor has it, from completions
            var item = request.Input.ToOmniSharpCompletionItem();
            server.MoveToOmniSharp(item);

            var response = await server.OmniSharpServer.SendAsync<OmniSharpCompletionAfterInsertResponse>(new OmniSharpCompletionAfterInsertRequest
            {
                Item = item
            }, cancellationToken);

            if (response?.Changes != null)
            {
                response.Changes = server.WithoutLoadedCode(response.Changes);
            }

            // Where the cursor goes
            if (response is { Line: { } line, Column: { } column })
            {
                response.Column = server.EditorColumnOf(line, column);
            }

            return response;
        }
    }
}
