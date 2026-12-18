using MediatR;

namespace NetPad.Plugins.OmniSharp.Features.BlockStructure;

public class GetBlockStructureQuery(Guid scriptId) : OmniSharpScriptQuery<BlockStructureResponse?>(scriptId)
{
    public class Handler(AppOmniSharpServer server) : IRequestHandler<GetBlockStructureQuery, BlockStructureResponse?>
    {
        public async Task<BlockStructureResponse?> Handle(GetBlockStructureQuery request, CancellationToken cancellationToken)
        {
            var response = await server.OmniSharpServer.SendAsync<BlockStructureResponse>(new OmniSharpBlockStructureRequest
            {
                FileName = server.Project.UserProgramFilePath
            }, cancellationToken);

            if (response?.Spans != null && server.LoadedCode != null)
            {
                response.Spans = response.Spans
                    .Where(s => !server.IsLoadedCode(s.Range.Start.Line, s.Range.Start.Column))
                    .Select(s => new BlockStructureResponse.CodeFoldingBlock
                    {
                        Range = server.ToEditor(s.Range),
                        Kind = s.Kind
                    })
                    .ToArray();
            }

            return response;
        }
    }
}
