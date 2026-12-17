namespace RevolutionaryWebApp.Server.Models.Suggestions;

using Microsoft.EntityFrameworkCore;

public static class SuggestionModelConfiguration
{
    /// <summary>
    ///   Text search configuration used for the suggestion search vector. Queries need to use the same
    ///   configuration.
    /// </summary>
    public const string SearchConfiguration = "english";

    public static void Configure(ModelBuilder modelBuilder, bool isNpgsql)
    {
        modelBuilder.Entity<Suggestion>(entity =>
        {
            entity.HasOne(s => s.Author).WithMany().HasForeignKey(s => s.AuthorId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(s => s.RespondedBy).WithMany().HasForeignKey(s => s.RespondedById)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(s => s.EditedBy).WithMany().HasForeignKey(s => s.EditedById)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(s => s.DuplicateOf).WithMany(s => s.Duplicates).HasForeignKey(s => s.DuplicateOfId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasIndex(s => s.AuthorId);

            entity.HasMany(s => s.Tags).WithMany(t => t.Suggestions)
                .UsingEntity(join => join.ToTable("suggestion_tag_assignments"));

            if (isNpgsql)
            {
                entity.HasGeneratedTsVectorColumn(s => s.SearchVector!, SearchConfiguration,
                    s => new { s.Title, s.RawMarkdown });
                entity.HasIndex(s => s.SearchVector).HasMethod("GIN");
            }
            else
            {
                entity.Ignore(s => s.SearchVector);
            }
        });

        modelBuilder.Entity<SuggestionVote>(entity =>
        {
            entity.HasKey(v => new { v.SuggestionId, v.UserId });
            entity.HasIndex(v => new { v.UserId, v.CreatedAt });
            entity.HasOne(v => v.Suggestion).WithMany(s => s.Votes).HasForeignKey(v => v.SuggestionId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(v => v.User).WithMany().HasForeignKey(v => v.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SuggestionComment>(entity =>
        {
            entity.HasOne(c => c.Suggestion).WithMany(s => s.Comments).HasForeignKey(c => c.SuggestionId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(c => c.Author).WithMany().HasForeignKey(c => c.AuthorId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(c => c.EditedBy).WithMany().HasForeignKey(c => c.EditedById)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasIndex(c => c.AuthorId);
        });

        modelBuilder.Entity<SuggestionCommentReaction>(entity =>
        {
            entity.HasKey(r => new { r.CommentId, r.UserId, r.Reaction });
            entity.HasOne(r => r.Comment).WithMany(c => c.Reactions).HasForeignKey(r => r.CommentId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(r => r.User).WithMany().HasForeignKey(r => r.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(r => r.UserId);
        });

        modelBuilder.Entity<SuggestionSubscription>(entity =>
        {
            entity.HasKey(s => new { s.SuggestionId, s.UserId });
            entity.HasOne(s => s.Suggestion).WithMany(s => s.Subscriptions).HasForeignKey(s => s.SuggestionId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(s => s.User).WithMany().HasForeignKey(s => s.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(s => s.UserId);
        });
    }
}
