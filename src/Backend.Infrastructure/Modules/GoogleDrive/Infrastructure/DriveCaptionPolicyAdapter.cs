using Backend.Modules.GoogleDrive.Application;
using Backend.Modules.MediaAsset.Application;

namespace Backend.Modules.GoogleDrive.Infrastructure;

internal sealed class DriveCaptionPolicyAdapter : IMediaAssetDriveCaptionPolicy
{
    public bool OmitFolderName(string folderName)
        => string.Equals(folderName.Trim(), GoogleDriveRepository.DedicatedFolderName, StringComparison.Ordinal);
}
