using HackPDM.Adapters.Common;
using HackPDM.Core.Contracts;

using HotChocolate.Types;

namespace HackPDM.Adapters.GraphQl;

public sealed record PdmErrorDetail( string Key, string Value );

public sealed class PdmErrorType : ObjectType<PdmError>
{
	protected override void Configure( IObjectTypeDescriptor<PdmError> descriptor )
	{
		descriptor.Name( "PdmError" );
		descriptor.Ignore( static e => e.Details );
		descriptor.Field( "details" )
			.Type<ListType<NonNullType<ObjectType<PdmErrorDetail>>>>()
			.Resolve( static ctx =>
			{
				PdmError err = ctx.Parent<PdmError>();
				if( err.Details is null || err.Details.Count == 0 )
					return Array.Empty<PdmErrorDetail>();
				return err.Details.Select( static kv => new PdmErrorDetail( kv.Key, kv.Value ) ).ToArray();
			} );
	}
}

public sealed record SearchEntriesInput(
	string? NamePattern = null,
	string? PathPattern = null,
	string? Extension = null,
	int? FileTypeId = null,
	int? CategoryId = null,
	string? PropertyName = null,
	string? PropertyValue = null,
	string PropertyOperator = "ilike",
	bool LatestOnly = true,
	bool IncludeDeleted = false,
	int Limit = 500,
	int Offset = 0,
	bool PresentLocally = false,
	bool AllVersions = false );

public sealed record PlanGetLatestInput(
	int? DirectoryId = null,
	IReadOnlyList<int>? EntryIds = null,
	bool Recursive = false,
	bool OverwriteLocalModified = false );

public sealed record ExecuteGetLatestInput(
	int? DirectoryId = null,
	IReadOnlyList<int>? EntryIds = null,
	bool Recursive = false,
	bool OverwriteLocalModified = false,
	string? ExpectedPlanDigest = null );

public sealed record PlanCheckoutInput(
	IReadOnlyList<int>? EntryIds = null,
	int? DirectoryId = null,
	bool Recursive = false,
	bool IncludeDependencies = true );

public sealed record ExecuteCheckoutInput(
	IReadOnlyList<int>? EntryIds = null,
	int? DirectoryId = null,
	bool Recursive = false,
	bool DownloadLatestFirst = true,
	bool IncludeDependencies = true,
	string? ExpectedPlanDigest = null );

public sealed record PlanUnCheckoutInput(
	IReadOnlyList<int> EntryIds,
	bool IncludeDependencies = true,
	bool ForceOtherMachine = false );

public sealed record ExecuteUnCheckoutInput(
	IReadOnlyList<int> EntryIds,
	bool IncludeDependencies = true,
	bool RevertLocalChanges = false,
	string? ExpectedPlanDigest = null,
	bool ForceOtherMachine = false );

public sealed record PlanCommitInput(
	IReadOnlyList<string>? LocalPaths = null,
	IReadOnlyList<int>? EntryIds = null,
	int? DirectoryId = null,
	bool Recursive = false,
	string? Comment = null );

public sealed record ExecuteCommitInput(
	IReadOnlyList<string>? LocalPaths = null,
	IReadOnlyList<int>? EntryIds = null,
	int? DirectoryId = null,
	bool Recursive = false,
	string? Comment = null,
	bool SkipBrokenDependencies = false,
	string? ExpectedPlanDigest = null );

public sealed record PlanLogicalDeleteInput(
	IReadOnlyList<int> EntryIds,
	bool DeleteUnmodifiedLocalFiles = false );

public sealed record ExecuteLogicalDeleteInput(
	IReadOnlyList<int> EntryIds,
	string? ExpectedPlanDigest = null,
	bool DeleteUnmodifiedLocalFiles = false );

public sealed record PlanRestoreInput(
	IReadOnlyList<int>? EntryIds = null,
	int? DirectoryId = null,
	bool Recursive = false,
	IReadOnlyList<int>? DirectoryIds = null );

public sealed record ExecuteRestoreInput(
	IReadOnlyList<int>? EntryIds = null,
	int? DirectoryId = null,
	bool Recursive = false,
	string? ExpectedPlanDigest = null,
	IReadOnlyList<int>? DirectoryIds = null );

public sealed record PlanPermanentDeleteInput( IReadOnlyList<int> EntryIds );

public sealed record ExecutePermanentDeleteInput(
	IReadOnlyList<int> EntryIds,
	bool ConfirmPermanentDeletion = false,
	string? ExpectedPlanDigest = null );

public sealed record PlanVersionDownloadInput(
	IReadOnlyList<int> VersionIds,
	DownloadTargetKind Target = DownloadTargetKind.TempFolder );

public sealed record ExecuteDownloadVersionsInput(
	IReadOnlyList<int> VersionIds,
	DownloadTargetKind Target = DownloadTargetKind.TempFolder,
	FileConflictResolution ConflictResolution = FileConflictResolution.Fail,
	string? ExpectedPlanDigest = null );

public sealed record UploadPreviewImageInput(
	int VersionId,
	string? LocalImagePath = null,
	string? ImageBase64 = null );

// --- Typed Mutation Payloads ---

public sealed record GetLatestPlanPayload( GetLatestPlanDto? Plan = null, PdmError? Error = null );
public sealed record CheckoutPlanPayload( CheckoutPlanDto? Plan = null, PdmError? Error = null );
public sealed record UnCheckoutPlanPayload( UnCheckoutPlanDto? Plan = null, PdmError? Error = null );
public sealed record CommitPlanPayload( CommitPlanDto? Plan = null, PdmError? Error = null );
public sealed record DeletePlanPayload( DeletePlanDto? Plan = null, PdmError? Error = null );
public sealed record RestorePlanPayload( RestorePlanDto? Plan = null, PdmError? Error = null );
public sealed record PermanentDeletePlanPayload( PermanentDeletePlanDto? Plan = null, PdmError? Error = null );
public sealed record VersionDownloadPlanPayload( VersionDownloadPlanDto? Plan = null, PdmError? Error = null );

public sealed record OperationHandlePayload(
	string? OperationId = null,
	OperationJobStatus Status = OperationJobStatus.Running,
	PdmError? Error = null );

public sealed record PreviewUploadPayload(
	PreviewUploadOutcomeDto? Outcome = null,
	PdmError? Error = null );
