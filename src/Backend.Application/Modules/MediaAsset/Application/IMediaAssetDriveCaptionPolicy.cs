namespace Backend.Modules.MediaAsset.Application;

public interface IMediaAssetDriveCaptionPolicy
{
    bool OmitFolderName(string folderName);
}
