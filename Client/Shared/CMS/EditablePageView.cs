namespace RevolutionaryWebApp.Client.Shared.CMS;

using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using RevolutionaryWebApp.Shared;
using RevolutionaryWebApp.Shared.Models;
using RevolutionaryWebApp.Shared.Models.Enums;
using RevolutionaryWebApp.Shared.Models.Pages;
using RevolutionaryWebApp.Shared.Notifications;
using Services;

/// <summary>
///   Base class for all single page view editors (posts, pages, wiki pages)
/// </summary>
public abstract class EditablePageView : SingleResourcePage<VersionedPageDTO, VersionedPageUpdated, long>,
    INotificationHandler<PageEditNotice>, IAsyncDisposable
{
    protected SiteNoticeType saveMessageType = SiteNoticeType.Danger;
    protected string? saveMessage;
    protected bool processingSave;

    protected bool versionConflict;
    protected int? editedVersion;

    protected DateTime? someoneElseEditTime;
    protected long? someoneElseEditId;

    private const string ErrorAboutSendingEditMessage =
        "Failed to send notice to other users through the server that this page is being edited";

    private string? userEditedContent;
    private string? editComment;
    private bool editedProperties;
    private bool editedText;

    private bool ignoreNextChangeNotice;
    private DateTime? lastReportedEditing;
    private Timer checkEditConflictTimer;

    public EditablePageView()
    {
        checkEditConflictTimer = new Timer(OnTimer, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1));
    }

    protected abstract PageType EditedPageType { get; }

    protected string? UserEditedContent => userEditedContent;

    protected bool CanSaveChanges => HasEditedSomething && !processingSave;

    /// <summary>
    ///   True once something is edited, enables the save button. Except just updating the edit comment is not a valid
    ///   edit.
    /// </summary>
    protected bool HasEditedSomething => editedProperties || editedText;

    protected string? EditComment
    {
        get => editComment;
        set
        {
            if (value == string.Empty)
                value = null;

            if (value != null && value.Length > AppInfo.MaxPageEditCommentLength)
                value = value.Substring(0, AppInfo.MaxPageEditCommentLength);

            if (value == editComment)
                return;

            editComment = value;
            StateHasChanged();
        }
    }

    protected string? EditableContent
    {
        get => userEditedContent ?? Data?.LatestContent;
        set
        {
            if (value == Data?.LatestContent)
            {
                // Resetting edit status
                editedText = false;
                userEditedContent = null;
            }
            else
            {
                userEditedContent = value;

                if (!editedText)
                {
                    editedText = true;
                    StateHasChanged();
                }
            }
        }
    }

    public override void GetWantedListenedGroups(IUserGroupData currentUserGroups, ISet<string> groups)
    {
        switch (EditedPageType)
        {
            case PageType.Template:
                groups.Add(NotificationGroups.PageTemplateUpdatedPrefix + Id);
                break;
            case PageType.NormalPage:
                groups.Add(NotificationGroups.PageUpdatedPrefix + Id);
                break;
            case PageType.Post:
                groups.Add(NotificationGroups.PostUpdatedPrefix + Id);
                break;
            case PageType.WikiPage:
            {
                groups.Add(NotificationGroups.WikiPageUpdatedPrefix + Id);
                if (currentUserGroups.HasAccessLevel(GroupType.Developer))
                {
                    groups.Add(NotificationGroups.PrivateWikiPageUpdatedPrefix + Id);
                    groups.Add(NotificationGroups.PrivateWikiEditNotice);
                }

                break;
            }

            default:
                throw new ArgumentOutOfRangeException();
        }

        // Always listen for page editing status
        groups.Add(NotificationGroups.PageEditNotice);
    }

    public async Task Handle(PageEditNotice notification, CancellationToken cancellationToken)
    {
        if (Data == null)
            return;

        if (notification.PageId == Data.Id)
        {
            // If editor is current user, ignore as it is us doing the change
            if (notification.EditorUserId == GetCurrentUserId())
                return;

            // Got notice that someone else is editing this page, show a warning
            someoneElseEditId = notification.EditorUserId;
            someoneElseEditTime = DateTime.Now;
            await InvokeAsync(StateHasChanged);
        }
    }

    public virtual async ValueTask DisposeAsync()
    {
        await checkEditConflictTimer.DisposeAsync();
    }

    protected abstract string GetPageEndpoint();
    protected abstract long GetCurrentUserId();

    protected override bool OnUpdateNotificationReceived(VersionedPageDTO newData)
    {
        if (newData.Deleted)
        {
            OnDeleted();
            return true;
        }

        if (Data != null && Data.LatestContent != newData.LatestContent)
        {
            // When saving ourselves, we need to ignore the update that we caused
            if (ignoreNextChangeNotice)
            {
                ignoreNextChangeNotice = false;
                return true;
            }

            // Disallow switch to incorrect latest version (-1 is sent when the server sends an update but it hasn't
            // loaded all the versions)
            if (newData.VersionNumber < 0)
            {
                newData.VersionNumber = Data.VersionNumber;
            }

            // Let the user know that some bad stuff is going to happen if they keep editing
            versionConflict = true;
            StateHasChanged();
        }

        // Allow the data to change (the main body editor is made so that it doesn't lose the changes)
        return true;
    }

    protected override Task<VersionedPageDTO?> StartQuery()
    {
        return AccessHttp().GetFromJsonAsync<VersionedPageDTO>(GetPageEndpoint());
    }

    protected void OnEdited(string text)
    {
        // When first editing something the version number is locked in of the object to detect later if there is an
        // edit conflict
        if (Data != null)
            editedVersion ??= Data.VersionNumber;

        EditableContent = text;

        SendNoticeAboutEditingPage();
    }

    protected void ApplyHistoricalVersion(string text, int versionNumber)
    {
        OnEdited(text);

        if (string.IsNullOrWhiteSpace(EditComment))
        {
            EditComment = $"Text revert to version {versionNumber}";
        }

        StateHasChanged();
    }

    protected abstract HttpClient AccessHttp();

    protected void OnPropertiesChanged()
    {
        if (!editedProperties)
        {
            editedProperties = true;
            StateHasChanged();
        }

        SendNoticeAboutEditingPage();
    }

    protected async void OnDeleted()
    {
        Data?.Deleted = true;

        if (!processingSave)
        {
        }

        AccessHttp();

        await InvokeAsync(StateHasChanged);
    }

    protected async void OnRestored()
    {
        Data?.Deleted = false;

        await InvokeAsync(StateHasChanged);
    }

    protected void SuppressEditWarning()
    {
        versionConflict = false;
        StateHasChanged();
    }

    protected void ClearSaveMessage()
    {
        saveMessage = null;
    }

    protected async Task SaveChanges()
    {
        if (Data == null)
        {
            saveMessage = "No data object";
            await InvokeAsync(StateHasChanged);
            return;
        }

        processingSave = true;
        saveMessage = null;
        saveMessageType = SiteNoticeType.Danger;

        HttpResponseMessage result;

        // Prepare data from the DTO and our custom fields that are used to not get remote edits overriding all local
        // changes
        var dataToSend = Data.Clone();
        dataToSend.LatestContent = EditableContent ?? string.Empty;
        dataToSend.VersionNumber = editedVersion ?? dataToSend.VersionNumber;
        dataToSend.LastEditComment = EditComment;

        // When content has been edited, we expect the version number to increase; this allows multiple edits in a
        // row
        int nextVersionNumber = dataToSend.VersionNumber;
        if (dataToSend.LatestContent != Data.LatestContent)
        {
            ++nextVersionNumber;
        }

        if (!string.IsNullOrEmpty(Data.LatestContent) && string.IsNullOrWhiteSpace(dataToSend.LatestContent))
        {
            saveMessage = "Cannot set new page content to blank when it wasn't blank previously";
            processingSave = false;
            await InvokeAsync(StateHasChanged);
            return;
        }

        await InvokeAsync(StateHasChanged);
        ignoreNextChangeNotice = true;

        try
        {
            result = await AccessHttp().PutAsJsonAsync(GetPageEndpoint(), dataToSend);
        }
        catch (HttpRequestException e)
        {
            saveMessage = $"Network request failed: {e.Message}";
            processingSave = false;
            ignoreNextChangeNotice = false;
            await InvokeAsync(StateHasChanged);
            return;
        }

        var content = await result.Content.ReadAsStringAsync();
        processingSave = false;

        if (!result.IsSuccessStatusCode)
        {
            saveMessage = $"Error saving. If there is a version conflict please open a new tab and copy your changes " +
                $"there before attempting saving again. server responded with: {content}, {result.StatusCode}";
            ignoreNextChangeNotice = false;
        }
        else
        {
            saveMessage = "Changes saved successfully";
            saveMessageType = SiteNoticeType.Primary;
            editedProperties = false;
            editedText = false;
            userEditedContent = null;
            editComment = null;

            if (editedVersion != null)
                editedVersion = nextVersionNumber;

            // If we received an updated version number from the server, use that instead of what we calculated as
            // this fixes edits when a new version wasn't created (for example, when the previous version was blank)
            if (int.TryParse(content, out var serverVersionNumber))
            {
                if (editedVersion != serverVersionNumber)
                {
                    editedVersion = serverVersionNumber;
                    Console.WriteLine("Using updated version number from server: " + serverVersionNumber);
                }
            }

            if (EditedPageType == PageType.WikiPage)
            {
                // Reload the persisted permalink and visibility even if the notification was missed.
                await FetchData();
                ignoreNextChangeNotice = false;
            }
        }

        await InvokeAsync(StateHasChanged);
    }

    private async void SendNoticeAboutEditingPage()
    {
        if (processingSave)
            return;

        var now = DateTime.Now;

        if (lastReportedEditing == null || now - lastReportedEditing >= AppInfo.TimeBetweenReportEditingPage)
        {
            lastReportedEditing = now;

            HttpResponseMessage result;

            try
            {
                result = await AccessHttp().GetAsync($"api/v1/EditNotifications?pageId={Id}");
            }
            catch (HttpRequestException)
            {
                saveMessageType = SiteNoticeType.Warning;
                saveMessage = ErrorAboutSendingEditMessage;
                await InvokeAsync(StateHasChanged);
                return;
            }

            if (!result.IsSuccessStatusCode)
            {
                saveMessageType = SiteNoticeType.Warning;
                saveMessage = ErrorAboutSendingEditMessage;
                await InvokeAsync(StateHasChanged);
            }
            else
            {
                // Stop showing the error if the condition went away
                if (saveMessage == ErrorAboutSendingEditMessage)
                {
                    saveMessage = null;
                    await InvokeAsync(StateHasChanged);
                }
            }
        }
    }

    private async void OnTimer(object? state)
    {
        if (someoneElseEditTime != null)
        {
            var now = DateTime.Now;

            if (now - someoneElseEditTime > AppInfo.OtherUserEditStaleAfter)
            {
                // Assumed that other person is no longer editing this page, so stop the warning
                await InvokeAsync(() =>
                {
                    someoneElseEditId = null;
                    someoneElseEditTime = null;
                    StateHasChanged();
                });
            }
        }
    }
}
