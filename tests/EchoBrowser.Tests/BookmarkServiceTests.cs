using System.Linq;
using EchoBrowser.Models;
using EchoBrowser.Services;
using Xunit;

namespace EchoBrowser.Tests
{
    /// <summary>Lesezeichen ändern, löschen und das Löschen zurücknehmen.</summary>
    [Collection("BookmarkService")]
    public class BookmarkServiceTests
    {
        private readonly BookmarkService _service = BookmarkService.Instance;

        public BookmarkServiceTests()
        {
            _service.Bookmarks.Clear();
            _service.AddBookmark("A", "https://a.example/");
            var group = _service.AddGroup("Gruppe");
            _service.AddBookmark("G1", "https://g1.example/", group);
            _service.AddBookmark("G2", "https://g2.example/", group);
            _service.AddBookmark("B", "https://b.example/");
        }

        private Bookmark Group => _service.Bookmarks.Single(b => b.IsGroup);
        private Bookmark ByTitle(string title) => _service.Bookmarks.Concat(Group.Children).Single(b => b.Title == title);
        private string Bar => string.Join(",", _service.Bookmarks.Select(b => b.Title));
        private string InGroup => string.Join(",", Group.Children.Select(b => b.Title));

        [Theory]
        [InlineData("A")]
        [InlineData("B")]
        [InlineData("G1")]
        [InlineData("Gruppe")]
        public void Remove_ThenRestore_BringsBackTheSamePlace(string title)
        {
            string bar = Bar, inGroup = InGroup;
            var removed = _service.RemoveBookmark(ByTitle(title));

            Assert.NotNull(removed);
            Assert.DoesNotContain(_service.Bookmarks, b => b.Title == title);
            _service.Restore(removed!);
            Assert.Equal(bar, Bar);
            Assert.Equal(inGroup, InGroup);
        }

        [Fact]
        public void Restore_WhenTheGroupIsGone_UsesTheBar()
        {
            var removed = _service.RemoveBookmark(ByTitle("G2"))!;
            _service.RemoveBookmark(Group);
            _service.Restore(removed);
            Assert.Contains(removed.Bookmark, _service.Bookmarks);
        }

        [Fact]
        public void Remove_Unknown_ReturnsNull() =>
            Assert.Null(_service.RemoveBookmark(new Bookmark("X", "https://x.example/")));

        [Fact]
        public void Move_StopsAtTheEnds()
        {
            _service.Move(ByTitle("A"), -1);
            Assert.Equal("A,Gruppe,B", Bar);
            _service.Move(ByTitle("A"), +1);
            Assert.Equal("Gruppe,A,B", Bar);
            _service.Move(ByTitle("G2"), -1);
            Assert.Equal("G2,G1", InGroup);
            _service.Move(ByTitle("B"), +1);
            Assert.Equal("Gruppe,A,B", Bar);
        }

        [Fact]
        public void Update_KeepsThePlace_AndMovesBetweenGroupAndBar()
        {
            var a = ByTitle("A");
            _service.UpdateBookmark(a, "A2", "https://a2.example/", null);
            Assert.Equal("A2,Gruppe,B", Bar);
            Assert.Equal("https://a2.example/", a.Url);

            _service.UpdateBookmark(a, "A2", a.Url, Group);
            Assert.Equal("Gruppe,B", Bar);
            Assert.Equal("G1,G2,A2", InGroup);

            _service.UpdateBookmark(a, "A2", a.Url, null);
            Assert.Equal("Gruppe,B,A2", Bar);
        }

        [Fact]
        public void Update_OfADeletedBookmark_DoesNotReviveIt()
        {
            var a = ByTitle("A");
            _service.RemoveBookmark(a);
            _service.UpdateBookmark(a, "A2", a.Url, Group);
            Assert.Equal("Gruppe,B", Bar);
            Assert.Equal("G1,G2", InGroup);
        }
    }
}
