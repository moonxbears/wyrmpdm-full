using HackPDM.Adapters.Grpc.V1;
using HackPDM.Core.Contracts;
using HackPDM.Full.Graph;

namespace HackPDM.Adapters.Grpc;

internal static class ProtoMappers
{
	public static long ToUnixMs( DateTime dt )
	{
		DateTime utc = dt.Kind == DateTimeKind.Unspecified
			? DateTime.SpecifyKind( dt, DateTimeKind.Utc )
			: dt.ToUniversalTime();
		return new DateTimeOffset( utc ).ToUnixTimeMilliseconds();
	}

	public static long ToUnixMs( DateTimeOffset dto )
		=> dto == default ? 0L : dto.ToUnixTimeMilliseconds();

	public static ProgressEvent ToProto( PdmProgressEvent ev ) => new()
	{
		OperationId = ev.OperationId ?? string.Empty,
		OperationName = ev.OperationName ?? string.Empty,
		Kind = ev.Kind.ToString(),
		Phase = ev.Phase ?? string.Empty,
		Processed = ev.Processed,
		Total = ev.Total,
		Skipped = ev.Skipped,
		BytesTransferred = ev.BytesTransferred,
		TotalBytes = ev.TotalBytes,
		Message = ev.Message ?? string.Empty,
		TimestampUnixMs = ToUnixMs( ev.TimestampUtc ),
	};

	public static PdmItemErrorMsg ToProto( PdmItemError err ) => new()
	{
		ItemKey = err.ItemKey ?? string.Empty,
		Code = err.Code.ToString(),
		Message = err.Message ?? string.Empty,
		DisplayName = err.DisplayName ?? string.Empty,
	};

	public static SessionStatusReply ToProto( SessionStatusDto dto )
	{
		SessionStatusReply reply = new()
		{
			IsAuthenticated = dto.IsAuthenticated,
			UserId = dto.UserId,
			Username = dto.Username ?? string.Empty,
			Database = dto.Database ?? string.Empty,
			OdooUrl = dto.OdooUrl ?? string.Empty,
			NodeName = dto.NodeName ?? string.Empty,
			VaultRootPath = dto.VaultRootPath ?? string.Empty,
			TempRootPath = dto.TempRootPath ?? string.Empty,
			VersionMismatchMessage = dto.VersionMismatchMessage ?? string.Empty,
			IsPdmAdmin = dto.IsPdmAdmin,
			CredentialStoreDegraded = dto.CredentialStoreDegraded,
		};
		if( dto.NodeId is int nodeId )
			reply.NodeId = nodeId;
		if( dto.RootDirectoryId is int rootId )
			reply.RootDirectoryId = rootId;
		return reply;
	}

	public static DirectoryTreeNode ToProto( DirectoryTreeNodeDto dto )
	{
		DirectoryTreeNode node = new()
		{
			Id = dto.Id,
			Name = dto.Name ?? string.Empty,
			CompleteName = dto.CompleteName ?? string.Empty,
			EntryCount = dto.EntryCount,
			IsDeleted = dto.IsDeleted,
		};
		if( dto.ParentId is int parentId )
			node.ParentId = parentId;
		foreach( DirectoryTreeNodeDto child in dto.Children )
			node.Children.Add( ToProto( child ) );
		return node;
	}

	public static EntryItem ToProto( EntryDto dto )
	{
		EntryItem item = new()
		{
			Name = dto.Name ?? string.Empty,
			FullName = dto.FullName ?? string.Empty,
			Extension = dto.Extension ?? string.Empty,
			FileTypeName = dto.FileTypeName ?? string.Empty,
			CategoryName = dto.CategoryName ?? string.Empty,
			CheckoutUserName = dto.CheckoutUserName ?? string.Empty,
			LocalPath = dto.LocalPath ?? string.Empty,
			Checksum = dto.Checksum ?? string.Empty,
			Status = dto.Status.ToString(),
			Deleted = dto.Deleted,
			LocalOnly = dto.LocalOnly,
			CheckedOutToCurrentUser = dto.CheckedOutToCurrentUser,
			CheckoutNodeName = dto.CheckoutNodeName ?? string.Empty,
		};
		if( dto.EntryId is int entryId )
			item.EntryId = entryId;
		if( dto.DirectoryId is int dirId )
			item.DirectoryId = dirId;
		if( dto.LatestVersionId is int verId )
			item.LatestVersionId = verId;
		if( dto.Revision is int rev )
			item.Revision = rev;
		if( dto.SizeBytes is long size )
			item.SizeBytes = size;
		if( dto.LocalDate is DateTime localDt )
			item.LocalDateUnixMs = ToUnixMs( localDt );
		if( dto.RemoteDate is DateTime remoteDt )
			item.RemoteDateUnixMs = ToUnixMs( remoteDt );
		if( dto.CheckoutNodeId is int checkoutNodeId )
			item.CheckoutNodeId = checkoutNodeId;
		return item;
	}

	public static EntryListPage ToProto( EntryListPageDto dto )
	{
		EntryListPage page = new()
		{
			RemoteCount = dto.RemoteCount,
			LocalOnlyCount = dto.LocalOnlyCount,
			LocalAndRemoteCount = dto.LocalAndRemoteCount,
		};
		foreach( EntryDto entry in dto.Entries )
			page.Entries.Add( ToProto( entry ) );
		return page;
	}

	public static SearchResults ToProto( SearchResultsDto dto )
	{
		SearchResults res = new()
		{
			TotalCount = dto.TotalCount,
			HasMore = dto.HasMore,
		};
		foreach( SearchResultItemDto item in dto.Items )
		{
			res.Items.Add( new SearchResultItem
			{
				EntryId = item.EntryId,
				LatestVersionId = item.LatestVersionId,
				Name = item.Name ?? string.Empty,
				FullName = item.FullName ?? string.Empty,
				Revision = item.Revision,
				FileSize = item.FileSize,
				DirectoryCompleteName = item.DirectoryCompleteName ?? string.Empty,
				FileTypeName = item.FileTypeName ?? string.Empty,
				CheckoutUserName = item.CheckoutUserName ?? string.Empty,
				Deleted = item.Deleted,
			} );
		}
		return res;
	}

	public static EntryDetailsBundle ToProto( EntryDetailsBundleDto dto )
	{
		EntryDetailsBundle bundle = new() { EntryId = dto.EntryId };
		foreach( VersionHistoryDto h in dto.History )
		{
			VersionHistoryItem item = new()
			{
				VersionId = h.VersionId,
				EntryId = h.EntryId,
				Name = h.Name ?? string.Empty,
				Revision = h.Revision,
				AttachmentId = h.AttachmentId,
				FileSize = h.FileSize,
				Checksum = h.Checksum ?? string.Empty,
				CreatedByName = h.CreatedByName ?? string.Empty,
				FullName = h.FullName ?? string.Empty,
				DirectoryCompleteName = h.DirectoryCompleteName ?? string.Empty,
				HasPreview = h.HasPreview,
			};
			if( h.FileModifyStamp is DateTime modDt )
				item.FileModifyStampUnixMs = ToUnixMs( modDt );
			if( h.CreatedDate is DateTime createdDt )
				item.CreatedDateUnixMs = ToUnixMs( createdDt );
			bundle.History.Add( item );
		}
		foreach( VersionRelationDto p in dto.Parents )
			bundle.Parents.Add( ToProto( p ) );
		foreach( VersionRelationDto c in dto.Children )
			bundle.Children.Add( ToProto( c ) );
		foreach( VersionPropertyDto prop in dto.Properties )
		{
			bundle.Properties.Add( new VersionPropertyItem
			{
				Id = prop.Id,
				Name = prop.Name ?? string.Empty,
				Value = prop.Value ?? string.Empty,
				PropType = prop.PropType.ToString(),
			} );
		}
		return bundle;
	}

	public static VersionRelationItem ToProto( VersionRelationDto dto ) => new()
	{
		ChildVersionId = dto.ChildVersionId,
		ParentVersionId = dto.ParentVersionId,
		EntryId = dto.EntryId,
		EntryName = dto.EntryName ?? string.Empty,
		Revision = dto.Revision,
		FullName = dto.FullName ?? string.Empty,
		VersionName = dto.VersionName ?? string.Empty,
		FileTypeName = dto.FileTypeName ?? string.Empty,
		Count = dto.Count,
		Checksum = dto.Checksum ?? string.Empty,
	};

	public static GetLatestPlan ToProto( GetLatestPlanDto dto )
	{
		GetLatestPlan plan = new()
		{
			PlanDigest = dto.PlanDigest ?? string.Empty,
			Recursive = dto.Recursive,
			EstimatedBytes = dto.EstimatedBytes,
		};
		if( dto.DirectoryId is int dirId )
			plan.DirectoryId = dirId;
		plan.TargetEntryIds.AddRange( dto.TargetEntryIds );
		plan.ResolvedVersionIds.AddRange( dto.ResolvedVersionIds );
		plan.ModifiedLocalPaths.AddRange( dto.ModifiedLocalPaths );
		plan.BlockedPaths.AddRange( dto.BlockedPaths );
		return plan;
	}

	public static DownloadOutcome ToProto( DownloadOutcomeDto dto )
	{
		DownloadOutcome msg = new()
		{
			DownloadedCount = dto.DownloadedCount,
			SkippedCount = dto.SkippedCount,
			FailedCount = dto.FailedCount,
			BytesDownloaded = dto.BytesDownloaded,
			ResumeSaved = dto.ResumeSaved,
		};
		msg.FailedVersionIds.AddRange( dto.FailedVersionIds );
		if( dto.ItemErrors is not null )
		{
			foreach( PdmItemError err in dto.ItemErrors )
				msg.ItemErrors.Add( ToProto( err ) );
		}
		return msg;
	}

	public static CheckoutPlan ToProto( CheckoutPlanDto dto )
	{
		CheckoutPlan plan = new() { PlanDigest = dto.PlanDigest ?? string.Empty };
		plan.RequestedEntryIds.AddRange( dto.RequestedEntryIds );
		plan.TargetEntryIds.AddRange( dto.TargetEntryIds );
		plan.DependencyEntryIds.AddRange( dto.DependencyEntryIds );
		plan.AlreadyCheckedOutToOtherIds.AddRange( dto.AlreadyCheckedOutToOtherIds );
		plan.LocalModifiedPaths.AddRange( dto.LocalModifiedPaths );
		return plan;
	}

	public static CheckoutOutcome ToProto( CheckoutOutcomeDto dto )
	{
		CheckoutOutcome msg = new()
		{
			DownloadedCount = dto.DownloadedCount,
			SkippedCount = dto.SkippedCount,
			FailedCount = dto.FailedCount,
		};
		msg.CheckedOutEntryIds.AddRange( dto.CheckedOutEntryIds );
		if( dto.ItemErrors is not null )
		{
			foreach( PdmItemError err in dto.ItemErrors )
				msg.ItemErrors.Add( ToProto( err ) );
		}
		return msg;
	}

	public static UnCheckoutPlan ToProto( UnCheckoutPlanDto dto )
	{
		UnCheckoutPlan plan = new() { PlanDigest = dto.PlanDigest ?? string.Empty };
		plan.TargetEntryIds.AddRange( dto.TargetEntryIds );
		plan.DependencyEntryIds.AddRange( dto.DependencyEntryIds );
		plan.ModifiedLocalPaths.AddRange( dto.ModifiedLocalPaths );
		return plan;
	}

	public static UnCheckoutOutcome ToProto( UnCheckoutOutcomeDto dto )
	{
		UnCheckoutOutcome msg = new()
		{
			RevertedFileCount = dto.RevertedFileCount,
			KeptModifiedCount = dto.KeptModifiedCount,
			FailedCount = dto.FailedCount,
		};
		msg.ReleasedEntryIds.AddRange( dto.ReleasedEntryIds );
		if( dto.ItemErrors is not null )
		{
			foreach( PdmItemError err in dto.ItemErrors )
				msg.ItemErrors.Add( ToProto( err ) );
		}
		return msg;
	}

	public static CommitPlan ToProto( CommitPlanDto dto )
	{
		CommitPlan plan = new()
		{
			PlanDigest = dto.PlanDigest ?? string.Empty,
			EstimatedUploadBytes = dto.EstimatedUploadBytes,
		};
		plan.LocalPaths.AddRange( dto.LocalPaths );
		plan.EntryIds.AddRange( dto.EntryIds );
		plan.BrokenDependencies.AddRange( dto.BrokenDependencies );
		plan.IgnoredOrRestrictedPaths.AddRange( dto.IgnoredOrRestrictedPaths );
		return plan;
	}

	public static CommitOutcome ToProto( CommitOutcomeDto dto )
	{
		CommitOutcome msg = new()
		{
			CommitId = dto.CommitId,
			CommittedCount = dto.CommittedCount,
			SkippedCount = dto.SkippedCount,
			FailedCount = dto.FailedCount,
			BytesUploaded = dto.BytesUploaded,
		};
		msg.CommittedPaths.AddRange( dto.CommittedPaths );
		if( dto.ItemErrors is not null )
		{
			foreach( PdmItemError err in dto.ItemErrors )
				msg.ItemErrors.Add( ToProto( err ) );
		}
		return msg;
	}

	public static DeletePlan ToProto( DeletePlanDto dto )
	{
		DeletePlan plan = new()
		{
			PlanDigest = dto.PlanDigest ?? string.Empty,
			IsPermanent = dto.IsPermanent,
		};
		plan.TargetEntryIds.AddRange( dto.TargetEntryIds );
		plan.BlockedEntryIds.AddRange( dto.BlockedEntryIds );
		return plan;
	}

	public static DeleteOutcome ToProto( DeleteOutcomeDto dto )
	{
		DeleteOutcome msg = new()
		{
			FailedCount = dto.FailedCount,
			IsPermanent = dto.IsPermanent,
		};
		msg.DeletedEntryIds.AddRange( dto.DeletedEntryIds );
		if( dto.ItemErrors is not null )
		{
			foreach( PdmItemError err in dto.ItemErrors )
				msg.ItemErrors.Add( ToProto( err ) );
		}
		return msg;
	}

	public static RestorePlan ToProto( RestorePlanDto dto )
	{
		RestorePlan plan = new()
		{
			PlanDigest = dto.PlanDigest ?? string.Empty,
			Recursive = dto.Recursive,
		};
		if( dto.DirectoryId is int dirId )
			plan.DirectoryId = dirId;
		plan.RestorableEntryIds.AddRange( dto.RestorableEntryIds );
		return plan;
	}

	public static RestoreOutcome ToProto( RestoreOutcomeDto dto )
	{
		RestoreOutcome msg = new()
		{
			FailedCount = dto.FailedCount,
			RestoredDirectoryCount = dto.RestoredDirectoryCount,
		};
		msg.RestoredEntryIds.AddRange( dto.RestoredEntryIds );
		if( dto.RestoredDirectoryIds is not null )
			msg.RestoredDirectoryIds.AddRange( dto.RestoredDirectoryIds );
		if( dto.ItemErrors is not null )
		{
			foreach( PdmItemError err in dto.ItemErrors )
				msg.ItemErrors.Add( ToProto( err ) );
		}
		return msg;
	}

	public static PermanentDeletePlan ToProto( PermanentDeletePlanDto dto )
	{
		PermanentDeletePlan plan = new()
		{
			PlanDigest = dto.PlanDigest ?? string.Empty,
			RequiresAdmin = dto.RequiresAdmin,
			CurrentUserIsAdmin = dto.CurrentUserIsAdmin,
		};
		plan.TargetEntryIds.AddRange( dto.TargetEntryIds );
		return plan;
	}

	public static DownloadTargetKind FromProto( DownloadTargetKindProto target ) => target switch
	{
		DownloadTargetKindProto.DownloadTargetKindWorkingFolder => DownloadTargetKind.WorkingFolder,
		_ => DownloadTargetKind.TempFolder,
	};

	public static DownloadTargetKindProto ToProto( DownloadTargetKind target ) => target switch
	{
		DownloadTargetKind.WorkingFolder => DownloadTargetKindProto.DownloadTargetKindWorkingFolder,
		_ => DownloadTargetKindProto.DownloadTargetKindTempFolder,
	};

	public static FileConflictResolution FromProto( FileConflictResolutionProto resolution ) => resolution switch
	{
		FileConflictResolutionProto.FileConflictResolutionOverwrite => FileConflictResolution.Overwrite,
		FileConflictResolutionProto.FileConflictResolutionSkip => FileConflictResolution.Skip,
		_ => FileConflictResolution.Fail,
	};

	public static VersionDownloadPlan ToProto( VersionDownloadPlanDto dto )
	{
		VersionDownloadPlan plan = new()
		{
			PlanDigest = dto.PlanDigest ?? string.Empty,
			Target = ToProto( dto.Target ),
			EstimatedBytes = dto.EstimatedBytes,
		};
		plan.VersionIds.AddRange( dto.VersionIds );
		plan.TargetPaths.AddRange( dto.TargetPaths );
		plan.ExistingConflicts.AddRange( dto.ExistingConflicts );
		return plan;
	}

	public static PreviewUploadOutcome ToProto( PreviewUploadOutcomeDto dto ) => new()
	{
		VersionId = dto.VersionId,
		Uploaded = dto.Uploaded,
		ByteLength = dto.ByteLength,
	};

	public static DomainEvent ToProto( PdmDomainEvent ev )
	{
		DomainEvent msg = new()
		{
			Sequence = ev.Sequence,
			TimestampUnixMs = ToUnixMs( ev.TimestampUtc ),
			Kind = ev.Kind.ToString(),
			CallId = ev.CallId ?? string.Empty,
			OperationId = ev.OperationId ?? string.Empty,
			OperationName = ev.OperationName ?? string.Empty,
			CallerId = ev.CallerId ?? string.Empty,
			Message = ev.Message ?? string.Empty,
		};
		if( ev.ChangedPaths is not null )
			msg.ChangedPaths.AddRange( ev.ChangedPaths );
		if( ev.IsLocked is bool locked )
			msg.IsLocked = locked;
		return msg;
	}

	public static GraphDirection FromProto( GraphDirectionProto dir ) => dir switch
	{
		GraphDirectionProto.GraphDirectionChildren => GraphDirection.Children,
		GraphDirectionProto.GraphDirectionParents => GraphDirection.Parents,
		_ => GraphDirection.Both,
	};

	public static DependencyGraphReply ToProto( DependencyGraph graph )
	{
		DependencyGraphReply reply = new() { Truncated = graph.Truncated };
		reply.Roots.AddRange( graph.Roots );
		foreach( GraphNode n in graph.Nodes )
		{
			reply.Nodes.Add( new GraphNodeMsg
			{
				Id = n.Id,
				Name = n.Name ?? string.Empty,
				Ext = n.Ext ?? string.Empty,
				Size = n.Size,
				Category = n.Category ?? string.Empty,
				VersionId = n.VersionId,
				Deleted = n.Deleted,
				CheckedOut = n.CheckedOut,
				Path = n.Path ?? string.Empty,
				CheckoutUser = n.CheckoutUser ?? string.Empty,
				TypeName = n.TypeName ?? string.Empty,
				Modified = n.Modified ?? string.Empty,
				Versions = n.Versions,
			} );
		}
		foreach( GraphEdge e in graph.Edges )
		{
			reply.Edges.Add( new GraphEdgeMsg { Parent = e.Parent, Child = e.Child } );
		}
		return reply;
	}
}
