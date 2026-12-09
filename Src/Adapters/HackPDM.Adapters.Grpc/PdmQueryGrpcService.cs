using System.Buffers;

using Google.Protobuf;

using Grpc.Core;

using HackPDM.Adapters.Grpc.V1;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;

namespace HackPDM.Adapters.Grpc;

public sealed class PdmQueryGrpcService( IPdmReadClient reads ) : PdmQueryService.PdmQueryServiceBase
{
	public const int MinChunkSizeBytes = 64 * 1024;
	public const int DefaultChunkSizeBytes = 128 * 1024;
	public const int MaxChunkSizeBytes = 256 * 1024;

	private readonly IPdmReadClient _reads = reads ?? throw new ArgumentNullException( nameof( reads ) );

	public override async Task<SessionStatusReply> GetSessionStatus( Empty request, ServerCallContext context )
	{
		PdmResult<SessionStatusDto> result = await _reads.GetSessionStatusAsync( context.CancellationToken ).ConfigureAwait( false );
		return ProtoMappers.ToProto( GrpcErrorMapper.UnwrapOrThrow( result ) );
	}

	public override async Task<DirectoryTreeNode> GetDirectoryTree( DirectoryTreeRequest request, ServerCallContext context )
	{
		PdmResult<DirectoryTreeNodeDto> result = await _reads.GetDirectoryTreeAsync(
			new DirectoryTreeQuery( request.IncludeEntryCounts, request.IncludeDeleted ),
			progress: null,
			ct: context.CancellationToken ).ConfigureAwait( false );
		return ProtoMappers.ToProto( GrpcErrorMapper.UnwrapOrThrow( result ) );
	}

	public override async Task<EntryListPage> ListEntries( ListEntriesRequest request, ServerCallContext context )
	{
		ListEntriesQuery query = new(
			DirectoryId: request.HasDirectoryId ? request.DirectoryId : null,
			DirectoryCompleteName: string.IsNullOrWhiteSpace( request.DirectoryCompleteName ) ? null : request.DirectoryCompleteName,
			LocalFolderPath: string.IsNullOrWhiteSpace( request.LocalFolderPath ) ? null : request.LocalFolderPath,
			IncludeLocalOnly: request.HasIncludeLocalOnly ? request.IncludeLocalOnly : true,
			IncludeDeleted: request.IncludeDeleted,
			IncludeFiltered: request.HasIncludeFiltered ? request.IncludeFiltered : true );

		PdmResult<EntryListPageDto> result = await _reads.ListDirectoryEntriesAsync(
			query,
			progress: null,
			ct: context.CancellationToken ).ConfigureAwait( false );
		return ProtoMappers.ToProto( GrpcErrorMapper.UnwrapOrThrow( result ) );
	}

	public override async Task<SearchResults> SearchEntries( SearchEntriesRequest request, ServerCallContext context )
	{
		SearchEntriesQuery query = new(
			NamePattern: string.IsNullOrWhiteSpace( request.NamePattern ) ? null : request.NamePattern,
			PathPattern: string.IsNullOrWhiteSpace( request.PathPattern ) ? null : request.PathPattern,
			Extension: string.IsNullOrWhiteSpace( request.Extension ) ? null : request.Extension,
			FileTypeId: request.HasFileTypeId ? request.FileTypeId : null,
			CategoryId: request.HasCategoryId ? request.CategoryId : null,
			PropertyName: string.IsNullOrWhiteSpace( request.PropertyName ) ? null : request.PropertyName,
			PropertyValue: string.IsNullOrWhiteSpace( request.PropertyValue ) ? null : request.PropertyValue,
			PropertyOperator: string.IsNullOrWhiteSpace( request.PropertyOperator ) ? "ilike" : request.PropertyOperator,
			LatestOnly: request.HasLatestOnly ? request.LatestOnly : true,
			IncludeDeleted: request.IncludeDeleted,
			Limit: request.Limit > 0 ? request.Limit : 500,
			Offset: Math.Max( 0, request.Offset ),
			PresentLocally: request.PresentLocally,
			AllVersions: request.AllVersions );

		PdmResult<SearchResultsDto> result = await _reads.SearchEntriesAsync( query, context.CancellationToken ).ConfigureAwait( false );
		return ProtoMappers.ToProto( GrpcErrorMapper.UnwrapOrThrow( result ) );
	}

	public override async Task<BatchEntryDetailsReply> GetEntryDetailsBatch( BatchEntryDetailsRequest request, ServerCallContext context )
	{
		BatchEntryDetailsQuery query = new(
			EntryIds: [ .. request.EntryIds ],
			IncludeHistory: request.HasIncludeHistory ? request.IncludeHistory : true,
			IncludeParents: request.HasIncludeParents ? request.IncludeParents : true,
			IncludeChildren: request.HasIncludeChildren ? request.IncludeChildren : true,
			IncludeProperties: request.HasIncludeProperties ? request.IncludeProperties : true );

		PdmResult<IReadOnlyDictionary<int, EntryDetailsBundleDto>> result =
			await _reads.GetEntryDetailsBatchAsync( query, context.CancellationToken ).ConfigureAwait( false );

		IReadOnlyDictionary<int, EntryDetailsBundleDto> map = GrpcErrorMapper.UnwrapOrThrow( result );
		BatchEntryDetailsReply reply = new();
		foreach( ( int entryId, EntryDetailsBundleDto bundle ) in map )
			reply.Entries[ entryId ] = ProtoMappers.ToProto( bundle );
		return reply;
	}

	public override async Task DownloadVersionContent(
		VersionContentRequest request,
		IServerStreamWriter<FileChunk> responseStream,
		ServerCallContext context )
	{
		if( request.VersionId <= 0 )
		{
			throw GrpcErrorMapper.ToRpcException( new PdmError(
				PdmErrorCode.InvalidInput,
				"version_id must be a positive integer." ) );
		}

		PdmResult<VersionContentStream> openResult = await _reads.OpenVersionContentStreamAsync(
			new ReadVersionContentQuery( request.VersionId ),
			context.CancellationToken ).ConfigureAwait( false );

		await using VersionContentStream content = GrpcErrorMapper.UnwrapOrThrow( openResult );

		int chunkSize = request.ChunkSizeBytes > 0
			? Math.Clamp( request.ChunkSizeBytes, MinChunkSizeBytes, MaxChunkSizeBytes )
			: DefaultChunkSizeBytes;

		byte[] buffer = ArrayPool<byte>.Shared.Rent( chunkSize );
		try
		{
			long offset = 0;
			long totalBytes = content.ContentLength;
			string checksum = content.Checksum ?? string.Empty;
			bool sentCompletionSha1 = false;

			while( true )
			{
				context.CancellationToken.ThrowIfCancellationRequested();
				int bytesRead = await content.Stream.ReadAsync( buffer.AsMemory( 0, chunkSize ), context.CancellationToken ).ConfigureAwait( false );
				if( bytesRead == 0 )
					break;

				bool isKnownFinal = totalBytes > 0 && offset + bytesRead >= totalBytes;
				if( isKnownFinal )
					sentCompletionSha1 = true;

				FileChunk chunk = new()
				{
					Data = ByteString.CopyFrom( buffer, 0, bytesRead ),
					Offset = offset,
					TotalBytes = totalBytes > 0 ? totalBytes : offset + bytesRead,
					Sha1WhenComplete = isKnownFinal ? checksum : string.Empty,
				};

				await responseStream.WriteAsync( chunk, context.CancellationToken ).ConfigureAwait( false );
				offset += bytesRead;
			}

			if( !sentCompletionSha1 )
			{
				await responseStream.WriteAsync(
					new FileChunk
					{
						Data = ByteString.Empty,
						Offset = offset,
						TotalBytes = offset,
						Sha1WhenComplete = checksum,
					},
					context.CancellationToken ).ConfigureAwait( false );
			}
		}
		catch( OperationCanceledException ) when( context.CancellationToken.IsCancellationRequested )
		{
			throw GrpcErrorMapper.ToRpcException( new PdmError( PdmErrorCode.Cancelled, "Download stream cancelled." ) );
		}
		finally
		{
			ArrayPool<byte>.Shared.Return( buffer );
		}
	}
}
