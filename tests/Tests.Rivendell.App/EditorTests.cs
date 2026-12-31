// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using Rivendell.Data;
using Rivendell.Domain;
using Wrap.Extensions;
using static Rivendell.App.Tests.PublishFixture;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.App.Tests;

/// <summary>
/// The zone, record and provider pages, down to the database and the files.
/// </summary>
public class EditorTests
{
	public class Records
	{
		[Theory]
		[InlineData("A", "data=192.0.2.9", "new 3600 IN A 192.0.2.9")]
		[InlineData("AAAA", "data=2001:db8::1", "new 3600 IN AAAA 2001:db8::1")]
		[InlineData("CNAME", "data=www", "new 3600 IN CNAME www.example.com.")]
		[InlineData("MX", "data=mail.example.net|priority=5", "new 3600 IN MX 5 mail.example.net.")]
		[InlineData("TXT", "data= v=spf1 \"-all\" ", "new 3600 IN TXT \" v=spf1 \\\"-all\\\" \"")]
		[InlineData("SRV", "data=sip|priority=1|weight=2|port=5060", "new 3600 IN SRV 1 2 5060 sip.example.com.")]
		[InlineData("CAA", "data=ca.example|flags=128|tag=issue", "new 3600 IN CAA 128 issue \"ca.example\"")]
		[InlineData("NS", "data=ns.example.net", "new 3600 IN NS ns.example.net.")]
		[InlineData("Other", "other-type=tlsa|data= 3 1 1 abcd ", "new 3600 IN TLSA 3 1 1 abcd")]
		[InlineData("Other", "other-type=CAA|data=0 contactemail \"a@b.c\"", "new 3600 IN CAA 0 contactemail \"a@b.c\"")]
		public async Task Each_Type_Can_Be_Added_Then_Edited_Unchanged(string type, string fields, string line)
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var values = Values($"type={type}|name=new|ttl=3600|{fields}");

			// Act
			var added = await RecordForm.SaveAsync(zone.Id, RecordForm.NewId, values, fixture.Editor, Ct);
			var text = fixture.ZoneText();
			var record = (await fixture.LoadAsync(zone.Id)).Records[^1];
			var form = Open(await RecordForm.ViewAsync(zone.Id, record.Id, FormValues.Empty, fixture.Editor, Ct));
			var edited = await RecordForm.SaveAsync(zone.Id, record.Id, Filled(form), fixture.Editor, Ct);

			// Assert
			Assert.Equal($"/zones/{zone.Id}", Url(added));
			Assert.Contains(line + "\n", text);
			Assert.Equal($"/zones/{zone.Id}", Url(edited));
			Assert.Equal(record, (await fixture.LoadAsync(zone.Id)).Records[^1]);
		}

		[Fact]
		public async Task The_Cursor_Starts_In_The_First_Field_Or_The_First_That_Is_Wrong()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var id = zone.Records[0].Id;

			// Act
			var opened = Open(await RecordForm.ViewAsync(zone.Id, id, FormValues.Empty, fixture.Editor, Ct));
			var reloaded = Open(await RecordForm.ViewAsync(zone.Id, id, Filled(opened, "ddns=yes"), fixture.Editor, Ct));
			var refused = await RecordForm.SaveAsync(zone.Id, id, Filled(opened, "data=x"), fixture.Editor, Ct);

			// Assert: when a field loads the form again, the cursor must stay in that field
			Assert.Equal(["name"], Focused(opened));
			Assert.Empty(Focused(reloaded));
			Assert.Equal(
				["data"],
				Assert.IsType<Again<ZonePage>>(refused.AssertOk()).Page.Groups.SelectMany(x => x.Rows)
					.SelectMany(x => x.Form.Match(fNone: () => [], fSome: Focused)));

			static IEnumerable<string> Focused(FormModel form) =>
				form.Fields.Where(x => x.Focus).Select(x => x.Key);
		}

		[Fact]
		public async Task An_Edit_Keeps_What_Others_Have_Changed_Since_The_Form_Was_Opened()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var form = Open(await RecordForm.ViewAsync(
				zone.Id, zone.Records[0].Id, FormValues.Empty, fixture.Editor, Ct));
			(await AddAsync(fixture, zone, "type=A|name=other|ttl=300|data=192.0.2.2")).AssertOk();

			// Act
			var result = await RecordForm.SaveAsync(
				zone.Id,
				zone.Records[0].Id,
				Filled(form, "data=192.0.2.3|ddns=yes|comment= the web server "),
				fixture.Editor,
				Ct);

			// Assert
			Url(result);
			var saved = await fixture.LoadAsync(zone.Id);
			Assert.Equal(["192.0.2.3", "192.0.2.2"], saved.Records.Select(x => RDataText.Render(x.Data)));
			Assert.Equal("home", saved.Records[0].Ddns.AssertSome());
			Assert.Equal("the web server", saved.Records[0].Comment.AssertSome());
		}

		// the form loads itself again when the box is ticked
		[Theory]
		[InlineData("ddns=yes", "300")]
		[InlineData("ddns=yes|ttl=60", "60")] // chosen first, so it is kept
		[InlineData("ddns=", "3600")]
		[InlineData("ddns=yes|type=MX", "3600")] // ticked before the type was changed
		public async Task Ticking_Ddns_Suggests_A_Short_Ttl(string changes, string ttl)
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var ids = changes.Contains("type") ? [RecordForm.NewId] : new[] { RecordForm.NewId, zone.Records[0].Id };

			foreach (var id in ids)
			{
				var form = Open(await RecordForm.ViewAsync(zone.Id, id, FormValues.Empty, fixture.Editor, Ct));

				// Act
				var again = Open(await RecordForm.ViewAsync(
					zone.Id, id, Filled(form, changes), fixture.Editor, Ct));

				// Assert
				Assert.Equal(ttl, again.Fields.Single(x => x.Key == "ttl").Value);
			}
		}

		[Theory]
		[InlineData("60", "60")] // already shorter, so it isn't made longer
		[InlineData("300", "300")]
		[InlineData("900", "300")]
		public async Task Ticking_Ddns_Never_Makes_The_Ttl_Longer(string ttl, string expected)
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			Url(await AddAsync(fixture, zone, $"type=A|name=home|ttl={ttl}|data=192.0.2.2"));
			var id = (await fixture.LoadAsync(zone.Id)).Records[^1].Id;
			var form = Open(await RecordForm.ViewAsync(zone.Id, id, FormValues.Empty, fixture.Editor, Ct));

			// Act
			var again = Open(await RecordForm.ViewAsync(
				zone.Id, id, Filled(form, "ddns=yes"), fixture.Editor, Ct));

			// Assert
			Assert.Equal(expected, again.Fields.Single(x => x.Key == "ttl").Value);
		}

		[Theory]
		[InlineData("", "192.0.2.1", "3600")]
		[InlineData("data=192.0.2.9|ttl=60", "192.0.2.9", "60")] // changed after ticking, so it is kept
		public async Task Ticking_Ddns_Shows_Homes_Address_And_Unticking_Puts_Back_What_Was_There(
			string changes, string address, string ttl)
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var id = zone.Records[0].Id;
			await SeeHomeAsync(fixture);
			var form = Open(await RecordForm.ViewAsync(zone.Id, id, FormValues.Empty, fixture.Editor, Ct));

			// Act
			var ticked = Open(await RecordForm.ViewAsync(zone.Id, id, Filled(form, "ddns=yes"), fixture.Editor, Ct));
			var again = Open(await RecordForm.ViewAsync(zone.Id, id, Filled(ticked), fixture.Editor, Ct));
			var unticked = Open(await RecordForm.ViewAsync(
				zone.Id, id, Without(Filled(again, changes), "ddns"), fixture.Editor, Ct));
			var reticked = Open(await RecordForm.ViewAsync(
				zone.Id, id, Filled(unticked, "ddns=yes"), fixture.Editor, Ct));

			// Assert
			Assert.Equal(("8.8.8.8", "300"), AddressAndTtl(ticked));
			Assert.Equal(("8.8.8.8", "300"), AddressAndTtl(again));
			Assert.Equal((address, ttl), AddressAndTtl(unticked));
			Assert.False(unticked.Fields.Single(x => x.Key == "ddns").Choices[0].Selected);
			Assert.Equal("8.8.8.8", AddressAndTtl(reticked).Address);
		}

		// ticking the box didn't fill in 300 here, because the TTL was shorter already, so it was chosen
		[Fact]
		public async Task Unticking_Ddns_Keeps_A_Ttl_That_Was_Chosen_And_Not_Suggested()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var id = zone.Records[0].Id;
			await SeeHomeAsync(fixture);
			var form = Open(await RecordForm.ViewAsync(zone.Id, id, FormValues.Empty, fixture.Editor, Ct));
			var ticked = Open(await RecordForm.ViewAsync(
				zone.Id, id, Filled(form, "ttl=60|ddns=yes"), fixture.Editor, Ct));

			// Act
			var unticked = Open(await RecordForm.ViewAsync(
				zone.Id, id, Without(Filled(ticked, "ttl=300"), "ddns"), fixture.Editor, Ct));

			// Assert
			Assert.Equal(("8.8.8.8", "60"), AddressAndTtl(ticked));
			Assert.Equal(("192.0.2.1", "300"), AddressAndTtl(unticked));
		}

		[Fact]
		public async Task Unticking_Ddns_Puts_Back_The_Ttl_Even_If_The_Record_Has_Changed_Since()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var id = zone.Records[0].Id;
			await SeeHomeAsync(fixture);
			var form = Open(await RecordForm.ViewAsync(zone.Id, id, FormValues.Empty, fixture.Editor, Ct));
			var ticked = Open(await RecordForm.ViewAsync(zone.Id, id, Filled(form, "ddns=yes"), fixture.Editor, Ct));
			Url(await RecordForm.SaveAsync(zone.Id, id, Filled(form, "ttl=900"), fixture.Editor, Ct));

			// Act
			var unticked = Open(await RecordForm.ViewAsync(
				zone.Id, id, Without(Filled(ticked), "ddns"), fixture.Editor, Ct));

			// Assert
			Assert.Equal(("192.0.2.1", "3600"), AddressAndTtl(unticked));
		}

		// or the record would keep home's address, which nothing would put right later
		[Fact]
		public async Task Saving_Before_The_Form_Has_Loaded_Again_Puts_Back_What_Was_There_Before_Ddns()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var id = zone.Records[0].Id;
			await SeeHomeAsync(fixture);
			var form = Open(await RecordForm.ViewAsync(zone.Id, id, FormValues.Empty, fixture.Editor, Ct));
			var ticked = Open(await RecordForm.ViewAsync(zone.Id, id, Filled(form, "ddns=yes"), fixture.Editor, Ct));

			// Act
			Url(await RecordForm.SaveAsync(
				zone.Id, id, Without(Filled(ticked, "comment=x"), "ddns"), fixture.Editor, Ct));

			// Assert
			var saved = (await fixture.LoadAsync(zone.Id)).Records[0];
			Assert.Equal(("192.0.2.1", 3600u), (RDataText.Render(saved.Data), saved.Ttl));
			saved.Ddns.AssertNone();
		}

		// or home's address would be left as the target of an MX record
		[Fact]
		public async Task Choosing_Another_Type_Puts_Back_What_Was_There_Before_Ddns()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			await SeeHomeAsync(fixture);
			var ticked = Open(await RecordForm.ViewAsync(
				zone.Id, RecordForm.NewId, Values("type=A|data=mail|ttl=3600|ddns=yes"), fixture.Editor, Ct));

			// Act
			var mx = Open(await RecordForm.ViewAsync(
				zone.Id, RecordForm.NewId, Filled(ticked, "type=MX"), fixture.Editor, Ct));

			// Assert
			Assert.Equal(("8.8.8.8", "300"), AddressAndTtl(ticked));
			Assert.Equal(("mail", "3600"), AddressAndTtl(mx));
		}

		[Fact]
		public async Task A_Record_Is_Saved_With_Homes_Address_When_Ddns_Is_Ticked()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			await SeeHomeAsync(fixture);
			var ticked = Open(await RecordForm.ViewAsync(
				zone.Id, RecordForm.NewId, Values("type=A|name=home|ddns=yes"), fixture.Editor, Ct));

			// Act
			Url(await RecordForm.SaveAsync(zone.Id, RecordForm.NewId, Filled(ticked), fixture.Editor, Ct));

			// Assert
			var saved = (await fixture.LoadAsync(zone.Id)).Records[^1];
			Assert.Equal(("8.8.8.8", 300u), (RDataText.Render(saved.Data), saved.Ttl));
			Assert.Equal("home", saved.Ddns.AssertSome());
		}

		[Fact]
		public async Task Ticking_Ddns_Keeps_The_Address_And_Says_So_If_Homes_Is_Not_Known()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var id = zone.Records[0].Id;
			var form = Open(await RecordForm.ViewAsync(zone.Id, id, FormValues.Empty, fixture.Editor, Ct));

			// Act
			var ticked = Open(await RecordForm.ViewAsync(zone.Id, id, Filled(form, "ddns=yes"), fixture.Editor, Ct));

			// Assert
			Assert.Equal(("192.0.2.1", "300"), AddressAndTtl(ticked));
			Assert.Contains("not been seen yet", ticked.Fields.Single(x => x.Key == "ddns").Hint);
		}

		// otherwise saving a form that was opened before home's address changed would publish the old one again
		[Theory]
		[InlineData("comment=x", "8.8.4.4")]
		[InlineData("ddns=", "8.8.4.4")] // nothing would put this one right later
		[InlineData("data=8.8.8.8", "8.8.8.8")] // typed, such as when the relay can't be reached
		[InlineData("data=8.8.8.8|ddns=", "8.8.8.8")]
		public async Task Saving_A_Record_Keeps_The_Address_It_Has_Now_Unless_Another_Was_Typed(string changes, string address)
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			Url(await AddAsync(fixture, zone, "type=A|name=home|ttl=300|data=192.0.2.2|ddns=yes"));
			var id = (await fixture.LoadAsync(zone.Id)).Records[^1].Id;
			var form = Open(await RecordForm.ViewAsync(zone.Id, id, FormValues.Empty, fixture.Editor, Ct));
			(await fixture.PublishAsync(new EditZone(
				zone.Id, x => HomeIp.Update(x, IPAddress.Parse("8.8.4.4")), PublishReason.Ddns))).AssertOk();

			// Act
			Url(await RecordForm.SaveAsync(zone.Id, id, Filled(form, changes), fixture.Editor, Ct));

			// Assert
			Assert.Equal(address, RDataText.Render((await fixture.LoadAsync(zone.Id)).Records[^1].Data));
		}

		// it reloads only when ticked: loading it again would tick the box of a saved record that was just unticked
		[Fact]
		public async Task A_Record_With_Ddns_Keeps_Its_Ttl_And_Does_Not_Reload_The_Form()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			Url(await AddAsync(fixture, zone, "type=A|name=home|ttl=3600|data=192.0.2.2|ddns=yes"));
			var saved = (await fixture.LoadAsync(zone.Id)).Records;

			// Act
			var without = Open(await RecordForm.ViewAsync(zone.Id, saved[0].Id, FormValues.Empty, fixture.Editor, Ct));
			var with = Open(await RecordForm.ViewAsync(zone.Id, saved[1].Id, FormValues.Empty, fixture.Editor, Ct));

			// Assert
			Assert.Equal("3600", with.Fields.Single(x => x.Key == "ttl").Value);
			with.Fields.Single(x => x.Key == "ddns").ReloadUrl.AssertNone();
			Assert.Equal(without.Url, without.Fields.Single(x => x.Key == "ddns").ReloadUrl.AssertSome());
		}

		[Fact]
		public async Task An_IPv6_Address_Can_Not_Use_Ddns()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();

			// Act
			var form = Open(await RecordForm.ViewAsync(
				zone.Id, RecordForm.NewId, Values("type=AAAA"), fixture.Editor, Ct));
			Url(await AddAsync(fixture, zone, "type=AAAA|name=six|ttl=300|data=2001:db8::1|ddns=yes"));

			// Assert
			Assert.DoesNotContain(form.Fields, x => x.Key == "ddns");
			(await fixture.LoadAsync(zone.Id)).Records[^1].Ddns.AssertNone();
		}

		[Fact]
		public async Task Every_Field_That_Can_Not_Be_Read_Is_Reported_At_Once_With_What_Was_Typed()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();

			// Act
			var result = await AddAsync(
				fixture, zone, "type=SRV|name=a b|ttl=x|priority=-1|weight=1|port=70000|data= ");

			// Assert
			var form = Refused(result);
			Assert.Equal(
				["name", "ttl", "priority", "port", "data"],
				form.Fields.Where(x => !x.Problems.IsEmpty).Select(x => x.Key));
			Assert.Empty(form.Problems);
			Assert.Equal("70000", form.Fields.Single(x => x.Key == "port").Value);
			Assert.Empty(fixture.Calls);
		}

		[Theory]
		[InlineData("0", "contactemail")]
		[InlineData("0", "issue 0 x\nevil 300 IN A 192.0.2.66 ;")] // would add a record: the tag isn't quoted
		[InlineData("7", "issue")]
		public async Task A_Choice_That_The_Form_Does_Not_Offer_Is_Refused(string flags, string tag)
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();

			// Act
			var result = await AddAsync(
				fixture, zone, $"type=CAA|name=|ttl=3600|flags={flags}|tag={tag}|data=ca.example");

			// Assert
			Assert.Equal(["data"], Refused(result).Fields.Where(x => !x.Problems.IsEmpty).Select(x => x.Key));
			Assert.Single((await fixture.LoadAsync(zone.Id)).Records);
		}

		[Fact]
		public async Task A_Clash_Is_Shown_On_The_Form_And_Beside_The_Other_Record()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();

			// Act
			var result = await AddAsync(fixture, zone, "type=CNAME|name=www|ttl=3600|data=other");

			// Assert
			var page = Assert.IsType<Again<ZonePage>>(result.AssertOk()).Page;
			var message = Assert.Single(page.Add.AssertSome().Fields.Single(x => x.Key == "name").Problems);
			Assert.Contains("only record at its name", message);
			Assert.Equal([message], Row(page, "A").Errors);
			Assert.Single((await fixture.LoadAsync(zone.Id)).Records);
		}

		[Fact]
		public async Task A_Ttl_That_Differs_From_The_Rest_Of_The_Set_Changes_Them_Only_When_Asked_To()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			const string Fields = "type=A|name=www|ttl=300|data=192.0.2.2";

			// Act
			var first = Refused(await AddAsync(fixture, zone, Fields));
			var second = await AddAsync(fixture, zone, Fields + "|whole-set=yes");

			// Assert
			Assert.NotEmpty(first.Fields.Single(x => x.Key == "ttl").Problems);
			Assert.Contains("(1)", first.Fields.Single(x => x.Key == "whole-set").Choices[0].Label);
			Url(second);
			Assert.Equal([300u, 300u], (await fixture.LoadAsync(zone.Id)).Records.Select(x => x.Ttl));
		}

		[Fact]
		public async Task Changing_The_Type_Keeps_What_Both_Types_Have()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();

			// Act
			var result = await RecordForm.ViewAsync(
				zone.Id, RecordForm.NewId, Values("type=MX|name=sub|ttl=60"), fixture.Editor, Ct);

			// Assert
			var form = Open(result);
			Assert.Equal(["type", "name", "ttl", "priority", "data", "comment"], form.Fields.Select(x => x.Key));
			Assert.Equal("sub", form.Fields[1].Value);
			Assert.Equal("1 minute (60)", form.Fields[2].Choices.Single(x => x.Selected).Label);
			Assert.Equal($"/zones/{zone.Id}/records/new", form.Fields[0].ReloadUrl.AssertSome());
		}

		[Fact]
		public async Task Delegations_And_Other_Types_Can_Be_Changed_But_Not_The_Providers_Nameservers()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			(await fixture.PublishAsync(new EditZone(
				zone.Id,
				x => x with
				{
					Records =
					[
						Rec(-1, "sub", "NS", "ns.example.net."),
						Rec(-2, "@", "CAA", "0 contactemail \"a@b.c\""),
						Rec(-3, "@", "TLSA", "3 1 1 abcd"),
					],
				},
				PublishReason.Import))).AssertOk();
			var saved = await fixture.LoadAsync(zone.Id);

			// Act
			var page = (await ZonePages.ViewAsync(zone.Id, fixture.Editor, Ct)).AssertOk();
			var form = Open(await RecordForm.ViewAsync(
				zone.Id, saved.Records[1].Id, FormValues.Empty, fixture.Editor, Ct));
			Url(await RecordForm.SaveAsync(
				zone.Id, saved.Records[1].Id, Filled(form, "data=0 contactemail \"d@e.f\""), fixture.Editor, Ct));
			Url(await RecordForm.DeleteAsync(zone.Id, saved.Records[0].Id, fixture.Editor));
			Url(await RecordForm.DeleteAsync(zone.Id, saved.Records[2].Id, fixture.Editor));

			// Assert
			Assert.Equal(["CAA", "TLSA", "NS"], page.Groups.Select(x => x.Type)); // last, as some are read-only (#112)
			Assert.Equal(["@", "@", "sub"], page.Groups[2].Rows.Select(x => x.Name));
			Assert.Equal([false, false, true], page.Groups[2].Rows.Select(x => x.Actions is Some<RecordActions>));
			Assert.Equal("Edit the CAA record", form.Title);
			Assert.Equal(["name", "ttl", "data", "comment"], form.Fields.Select(x => x.Key));
			Assert.Equal(
				new Raw("CAA", "0 contactemail \"d@e.f\""),
				Assert.Single((await fixture.LoadAsync(zone.Id)).Records).Data);
		}

		[Theory]
		[InlineData("type=NS|name=|data=ns.example.net", "name")] // the zone's own come from its providers
		[InlineData("type=Other|name=|other-type=ns|data=ns.example.net.", "name")]
		[InlineData("type=Other|name=x|other-type=SOA|data=a. b. 1 2 3 4 5", "data")]
		[InlineData("type=Other|name=x|other-type=dnskey|data=257 3 13 abcd", "data")]
		[InlineData("type=Other|name=x|other-type=TYPE2|data=ns.example.net.", "data")]
		[InlineData("type=Other|name=x|other-type=TLSA|data=3 1 1 ab\nevil 300 IN A 192.0.2.66", "data")]
		[InlineData("type=Other|name=x|other-type=TLSA 3 1 1 ab\nevil 300 IN A|data=192.0.2.66", "data")]
		[InlineData("type=Other|name=x|other-type= |data=", "other-type,data")]
		public async Task A_Delegation_Or_Other_Type_That_Breaks_The_Rules_Is_Refused(string fields, string wrong)
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();

			// Act
			var result = await AddAsync(fixture, zone, fields + "|ttl=3600");

			// Assert
			Assert.Equal(
				wrong,
				string.Join(',', Refused(result).Fields.Where(x => !x.Problems.IsEmpty).Select(x => x.Key)));
			Assert.Single((await fixture.LoadAsync(zone.Id)).Records);
		}

		[Fact]
		public async Task The_Ttl_Of_A_Whole_Set_Of_Another_Type_Can_Be_Changed()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			Url(await AddAsync(fixture, zone, "type=Other|other-type=TLSA|name=x|ttl=3600|data=3 1 1 ab"));
			const string Fields = "type=Other|other-type=tlsa|name=x|ttl=300|data=3 1 1 cd";

			// Act
			var first = Refused(await AddAsync(fixture, zone, Fields));
			Url(await AddAsync(fixture, zone, Fields + "|whole-set=yes"));

			// Assert
			Assert.Contains("(1)", first.Fields.Single(x => x.Key == "whole-set").Choices[0].Label);
			Assert.Equal(
				[3600u, 300u, 300u], (await fixture.LoadAsync(zone.Id)).Records.Select(x => x.Ttl));
		}

		// its box shows long text on several lines, so a browser no longer takes out the breaks in pasted text (#83).
		// Other characters that .NET calls line endings can be part of an imported record, so they stay
		[Fact]
		public async Task Line_Breaks_In_Text_Are_Left_Out()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();

			// Act
			Url(await AddAsync(fixture, zone, "type=TXT|name=key|ttl=3600|data=v=DKIM1; \r\np=abc\nd\fe\u0085\u2028\u2029f"));

			// Assert
			Assert.Equal(new Txt("v=DKIM1; p=abcd\fe\u0085\u2028\u2029f"), (await fixture.LoadAsync(zone.Id)).Records[^1].Data);
		}

		[Fact]
		public async Task A_Record_Can_Be_Deleted_Once()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var id = zone.Records[0].Id;

			// Act
			var first = await RecordForm.DeleteAsync(zone.Id, id, fixture.Editor);
			var second = await RecordForm.DeleteAsync(zone.Id, id, fixture.Editor);
			var edited = await RecordForm.SaveAsync(
				zone.Id, id, Values("name=www|ttl=3600|data=192.0.2.1"), fixture.Editor, Ct);

			// Assert
			Url(first);
			Assert.Equal("Deleted", Assert.IsType<Done<ZonePage>>(first.AssertOk()).Message); // what the popup says (#81)
			second.AssertFailure().AssertKind(FailureKind.NotFound);
			edited.AssertFailure().AssertKind(FailureKind.NotFound);
			Assert.Empty((await fixture.LoadAsync(zone.Id)).Records);
		}

		[Fact]
		public async Task What_The_Checker_Said_Is_Shown_At_The_Top_Of_The_Form()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			fixture.Broken.Add("named-checkzone");

			// Act
			var result = await AddAsync(fixture, zone, "type=A|name=a|ttl=3600|data=192.0.2.2");

			// Assert
			Assert.Contains("it is broken", Assert.Single(Refused(result).Problems));
		}
	}

	public class ZonesTests
	{
		[Fact]
		public async Task A_Zone_Can_Be_Added_Changed_And_Removed()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			await ProviderPages.AddAsync(ProviderValues("Hetzner", "ns1.first-ns.de"), fixture.Editor);
			await ProviderPages.AddAsync(ProviderValues("1984", "ns0.1984.is"), fixture.Editor);
			var providers = (await fixture.Editor.Providers(Ct)).AssertOk().ToDictionary(x => x.Name, x => x.Id);

			// Act: 1984 comes first in the list, but is added last, so Hetzner stays the MNAME
			var added = await ZoneForms.AddAsync(
				Values($"name=Example.com|providers={providers["Hetzner"]}"), fixture.Editor, Ct);
			var id = (await fixture.Editor.Zones(Ct)).AssertOk().Single().Id;
			var form = (await ZoneForms.SettingsAsync(id, fixture.Editor, Ct)).AssertOk().Form;
			var changed = await ZoneForms.SaveSettingsAsync(
				id,
				Filled(
					form,
					$"providers={providers["1984"]},{providers["Hetzner"]}|contact=dns@example.net|default-ttl=300"),
				fixture.Editor,
				Ct);
			var zone = await fixture.LoadAsync(id);
			var settings = (await ZoneForms.SettingsAsync(id, fixture.Editor, Ct)).AssertOk();
			var unticked = await ZoneForms.RemoveAsync(id, FormValues.Empty, fixture.Editor, Ct);
			var removed = await ZoneForms.RemoveAsync(id, Values("gone=yes"), fixture.Editor, Ct);

			// Assert
			Assert.Equal($"/zones/{id}", Url(added));
			Assert.Equal("hostmaster@example.com", form.Fields.Single(x => x.Key == "contact").Value);
			Assert.Equal($"/zones/{id}/settings", Url(changed)); // which now has the steps for 1984 (#94)
			Assert.Equal(["Hetzner", "1984"], settings.Setups.Select(x => x.Provider));
			Assert.Equal(["Hetzner", "1984"], zone.Providers.Select(x => x.Provider.Name));
			Assert.Equal(("dns.example.net.", 300u, 3600u), (zone.Soa.Rname.Value, zone.DefaultTtl, zone.Soa.Refresh));
			Assert.NotEmpty(Refused(unticked).Fields[0].Problems);
			Assert.Equal("/", Url(removed));
			Assert.Empty((await fixture.Editor.Zones(Ct)).AssertOk());
		}

		// some registrars list only a few, and the NS records must match what they list (#249)
		[Fact]
		public async Task Nameservers_That_Are_Unticked_Are_Not_Published_Or_Expected_At_The_Registrar()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await AddWithKeyAsync(fixture);
			var (first, second) = (Hetzner.NsNames[0], Hetzner.NsNames[1]);
			var before = (await ZoneForms.SettingsAsync(zone.Id, fixture.Editor, Ct)).AssertOk().Form;

			// Act
			var saved = await ZoneForms.SaveSettingsAsync(
				zone.Id, Filled(before, $"nameservers={second}"), fixture.Editor, Ct);
			var after = await fixture.LoadAsync(zone.Id);
			fixture.Seen = new Observation(
				after.Serial,
				M.Wrap(after.Serial),
				ImmutableDictionary<IPAddress, Result<Maybe<uint>>>.Empty,
				ImmutableArray.Create(second),
				DateTimeOffset.UnixEpoch);
			var settings = (await ZoneForms.SettingsAsync(zone.Id, fixture.Editor, Ct)).AssertOk();
			var page = (await ZonePages.ViewAsync(zone.Id, fixture.Editor, Ct)).AssertOk();

			// Assert
			Url(saved);
			Assert.Equal([true, true], Ticks(before));
			Assert.Equal([false, true], Ticks(settings.Form));
			Assert.Equal(zone.Serial + 1, after.Serial);
			Assert.DoesNotContain(first.Value, fixture.ZoneText());
			Assert.Contains($"IN SOA {second} ", fixture.ZoneText());
			Assert.Equal([second.Value], page.Groups.Single(x => x.Type == "NS").Rows.Select(x => x.Data));
			Assert.Equal("✓", page.Status.Rows.Single(x => x.Name == "Registrar").Pill.Text);
			Assert.DoesNotContain(page.Notices, x => x.Label.StartsWith("The registrar", StringComparison.Ordinal));
			Assert.Equal(
				[ZonePages.Display(second)],
				settings.Setups[0].Steps
					.SelectMany(x => x.Values)
					.Where(x => x.Label == "Nameserver")
					.Select(x => x.Value));
		}

		[Fact]
		public async Task Unticked_Nameservers_Stay_So_And_New_Ones_Start_Ticked()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var hetzner = zone.Providers[0].Provider;
			var form = (await ZoneForms.SettingsAsync(zone.Id, fixture.Editor, Ct)).AssertOk().Form;
			await ProviderPages.AddAsync(ProviderValues("1984", "ns0.1984.is"), fixture.Editor);
			var other = (await fixture.Editor.Providers(Ct)).AssertOk().Single(x => x.Id != hetzner.Id);

			// Act: a new provider, a new key and a new nameserver
			Url(await ZoneForms.SaveSettingsAsync(
				zone.Id,
				Filled(form, $"providers={hetzner.Id},{other.Id}|nameservers={hetzner.NsNames[1]}"),
				fixture.Editor,
				Ct));
			Url(await ProviderSetups.SaveKeyAsync(zone.Id, hetzner.Id, FormValues.Empty, fixture.Editor, Ct));
			(await fixture.PublishAsync(new EditProvider(
				hetzner.Id, x => x with { NsNames = [.. x.NsNames, Name("ns9.example.net")] }))).AssertOk();

			// Assert
			Assert.Equal(
				[hetzner.NsNames[1], Name("ns9.example.net"), Name("ns0.1984.is")],
				ZoneFile.Nameservers(await fixture.LoadAsync(zone.Id)));
		}

		// nobody unticked one that the form didn't show, so it must not be taken out of the zone (#249)
		[Fact]
		public async Task Nameservers_That_The_Form_Did_Not_Show_Are_Left_As_They_Were()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var hetzner = zone.Providers[0].Provider;
			await ProviderPages.AddAsync(ProviderValues("1984", "ns0.1984.is"), fixture.Editor);
			var other = (await fixture.Editor.Providers(Ct)).AssertOk().Single(x => x.Id != hetzner.Id);
			var form = (await ZoneForms.SettingsAsync(zone.Id, fixture.Editor, Ct)).AssertOk().Form;
			var sent = Filled(form, $"providers={hetzner.Id},{other.Id}|nameservers={hetzner.NsNames[1]}");
			Url(await ZoneForms.SaveSettingsAsync(zone.Id, sent, fixture.Editor, Ct));
			(await fixture.PublishAsync(new EditProvider(
				hetzner.Id, x => x with { NsNames = [.. x.NsNames, Name("ns9.example.net")] }))).AssertOk();

			// Act: the same form again, which was made before there was a second provider or a third nameserver
			var refused = Refused(await ZoneForms.SaveSettingsAsync(
				zone.Id, sent.With(Values("refresh=soon")), fixture.Editor, Ct));
			Url(await ZoneForms.SaveSettingsAsync(zone.Id, sent, fixture.Editor, Ct));

			// Assert
			Assert.Equal([false, true, true, true], Ticks(refused));
			Assert.Equal(
				[hetzner.NsNames[1], Name("ns9.example.net"), Name("ns0.1984.is")],
				ZoneFile.Nameservers(await fixture.LoadAsync(zone.Id)));
		}

		[Fact]
		public async Task Each_Nameserver_Says_Which_Providers_It_Belongs_To()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			await ProviderPages.AddAsync(ProviderValues("1984", "ns1.first-ns.de"), fixture.Editor);
			var ids = string.Join(',', (await fixture.Editor.Providers(Ct)).AssertOk().Select(x => x.Id));
			var form = (await ZoneForms.SettingsAsync(zone.Id, fixture.Editor, Ct)).AssertOk().Form;
			Url(await ZoneForms.SaveSettingsAsync(zone.Id, Filled(form, $"providers={ids}"), fixture.Editor, Ct));

			// Act
			var settings = (await ZoneForms.SettingsAsync(zone.Id, fixture.Editor, Ct)).AssertOk().Form;

			// Assert
			Assert.Equal(
				["ns1.first-ns.de (Hetzner, 1984)", "robotns2.second-ns.de (Hetzner)"],
				settings.Fields.Single(x => x.Key == "nameservers").Choices.Select(x => x.Label));
		}

		[Fact]
		public async Task A_Provider_With_No_Nameserver_Ticked_Has_No_Step_For_The_Registrar()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await AddWithKeyAsync(fixture);
			await ProviderPages.AddAsync(ProviderValues("1984", "ns0.1984.is"), fixture.Editor);
			var ids = string.Join(',', (await fixture.Editor.Providers(Ct)).AssertOk().Select(x => x.Id));
			var form = (await ZoneForms.SettingsAsync(zone.Id, fixture.Editor, Ct)).AssertOk().Form;
			Url(await ZoneForms.SaveSettingsAsync(zone.Id, Filled(form, $"providers={ids}"), fixture.Editor, Ct));

			// Act
			Url(await ZoneForms.SaveSettingsAsync(
				zone.Id, Filled(form, $"providers={ids}|nameservers=ns0.1984.is."), fixture.Editor, Ct));
			var setups = (await ZoneForms.SettingsAsync(zone.Id, fixture.Editor, Ct)).AssertOk().Setups;

			// Assert
			Assert.Equal(
				[false, true],
				setups.Select(x => x.Steps.Any(s => s.Values.Any(v => v.Label == "Nameserver"))));
		}

		// the example zone's key has a name that Hetzner wouldn't give it, so its steps would say only to make another
		private static async Task<Zone> AddWithKeyAsync(PublishFixture fixture)
		{
			var zone = await fixture.AddAsync();
			Url(await ProviderSetups.SaveKeyAsync(
				zone.Id, zone.Providers[0].Provider.Id, FormValues.Empty, fixture.Editor, Ct));
			return await fixture.LoadAsync(zone.Id);
		}

		[Fact]
		public async Task Settings_That_Are_Refused_Are_Reported_Beside_Their_Fields()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var form = (await ZoneForms.SettingsAsync(zone.Id, fixture.Editor, Ct)).AssertOk().Form;

			// Act
			var unreadable = await ZoneForms.SaveSettingsAsync(
				zone.Id, Filled(form, "contact=a.b@example.com|retry=soon"), fixture.Editor, Ct);
			var invalid = await ZoneForms.SaveSettingsAsync(
				zone.Id, Filled(form, "providers=|refresh=1|expire=1"), fixture.Editor, Ct);

			var bare = await ZoneForms.SaveSettingsAsync(
				zone.Id, Filled(form, "nameservers="), fixture.Editor, Ct);

			// Assert
			Assert.Equal(["nameservers"], Wrong(bare));
			Assert.Equal(["contact", "retry"], Wrong(unreadable));
			Assert.Equal(["providers", "refresh", "expire"], Wrong(invalid));
			Assert.Single(Assert.IsType<Again<SettingsPage>>(invalid.AssertOk()).Page.Setups); // as saved, not as typed
			Assert.Equal(zone.Serial, (await fixture.LoadAsync(zone.Id)).Serial);
		}

		[Theory]
		[InlineData("")]
		[InlineData("a b")]
		[InlineData("example.com")] // in use
		[InlineData("-example.org")] // BIND's tools would read it as their options (#156)
		public async Task A_Name_That_Can_Not_Be_Added_Is_Reported_Beside_Its_Field(string name)
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();

			// Act
			var result = await ZoneForms.AddAsync(
				Values($"name={name}|providers={zone.Providers[0].Provider.Id}"), fixture.Editor, Ct);

			// Assert
			Assert.Equal(["name"], Wrong(result));
			Assert.DoesNotContain("SQLite", Refused(result).Fields[0].Problems[0]);
		}

		[Fact]
		public async Task A_Change_That_Bind_Has_Not_Been_Told_About_Is_Shown_As_Pending()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var kept = await fixture.AddAsync("example.com");
			var gone = await fixture.AddAsync("example.org");
			var before = (await ZonePages.ViewAsync(kept.Id, fixture.Editor, Ct)).AssertOk();
			fixture.Broken.Add("rndc reload");
			fixture.Broken.Add("rndc reconfig");

			// Act
			Url(await AddAsync(fixture, kept, "type=A|name=a|ttl=3600|data=192.0.2.2"));
			Url(await ZoneForms.RemoveAsync(gone.Id, Values("gone=yes"), fixture.Editor, Ct));

			// Assert
			Assert.False(before.Pending);
			Assert.True((await ZonePages.ViewAsync(kept.Id, fixture.Editor, Ct)).AssertOk().Pending);
			var list = (await ZoneList.ViewAsync(1, M.None, fixture.Editor, Ct)).AssertOk();
			Assert.True(Assert.Single(list.Zones).Pending);
			Assert.Equal(["example.org"], list.Removed);
		}

		[Fact]
		public async Task Zones_Are_In_Pages_Of_50_And_One_On_Another_Page_Is_Not_Shown_As_Removed()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var zones = Enumerable.Range(0, 51)
				.Select(x => zone with { Name = DomainName.Parse($"zone{x:D2}.example").AssertOk() })
				.ToImmutableArray();
			var editor = fixture.Editor with
			{
				Zones = _ => R.Wrap(zones).AsTask(),
				Pending = _ => R.Wrap(ImmutableArray.Create(zones[50].Name)).AsTask(),
			};

			// Act
			var first = (await ZoneList.ViewAsync(1, M.None, editor, Ct)).AssertOk();
			var second = (await ZoneList.ViewAsync(2, M.None, editor, Ct)).AssertOk();

			// Assert
			Assert.Equal(zones[..50].Select(x => ZonePages.Display(x.Name)), first.Zones.Select(x => x.Name));
			Assert.Equal(new(1, M.None, "/?page=2"), first.Pager);
			Assert.Empty(first.Removed);
			Assert.Equal(("zone50.example", true), (Assert.Single(second.Zones).Name, second.Zones[0].Pending));
			Assert.Equal(new(2, "/", M.None), second.Pager);
		}

		[Fact]
		public async Task Zones_At_One_Provider_Are_In_Pages_That_Keep_The_Provider_And_Others_Are_Not_Shown_As_Removed()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var used = zone.Providers[0];
			var other = used with { Provider = used.Provider with { Id = used.Provider.Id + 1 } };
			var zones = Enumerable.Range(0, 102)
				.Select(x => zone with
				{
					Name = DomainName.Parse($"zone{x:D3}.example").AssertOk(),
					Providers = [x % 2 == 0 ? used : other],
				})
				.ToImmutableArray();
			var editor = fixture.Editor with
			{
				Zones = _ => R.Wrap(zones).AsTask(),
				Pending = _ => R.Wrap(ImmutableArray.Create(zones[1].Name)).AsTask(),
			};
			var url = $"/?provider={used.Provider.Id}";

			// Act
			var first = (await ZoneList.ViewAsync(1, used.Provider.Id, editor, Ct)).AssertOk();
			var second = (await ZoneList.ViewAsync(2, used.Provider.Id, editor, Ct)).AssertOk();

			// Assert
			Assert.Equal(50, first.Zones.Length);
			Assert.Equal(new(1, M.None, $"{url}&page=2"), first.Pager);
			Assert.Empty(first.Removed);
			Assert.Equal("zone100.example", Assert.Single(second.Zones).Name);
			Assert.Equal(new(2, url, M.None), second.Pager);
		}

		[Fact]
		public async Task With_No_Zones_The_List_Says_What_To_Do_Next()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();

			// Act
			var noProviders = (await ZoneList.ViewAsync(1, M.None, fixture.Editor, Ct)).AssertOk();
			Url(await ProviderPages.AddAsync(ProviderValues("Hetzner", "ns1.first-ns.de"), fixture.Editor));
			var noZones = (await ZoneList.ViewAsync(1, M.None, fixture.Editor, Ct)).AssertOk();
			await fixture.AddAsync();
			var one = (await ZoneList.ViewAsync(1, M.None, fixture.Editor, Ct)).AssertOk();

			// Assert
			Assert.Equal(["/providers/new"], noProviders.Empty.AssertSome().Actions.Select(x => x.Url));
			Assert.Equal(["/zones/import", "/zones/new"], noZones.Empty.AssertSome().Actions.Select(x => x.Url));
			one.Empty.AssertNone();
		}

		[Fact]
		public async Task Each_Record_Has_Its_Full_Name()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			foreach (var name in new[] { "@", "*.dev", "_sip._tcp" })
			{
				Url(await RecordForm.SaveAsync(
					zone.Id, RecordForm.NewId, Values($"type=TXT|name={name}|ttl=3600|data=x"), fixture.Editor, Ct));
			}

			// Act
			var page = (await ZonePages.ViewAsync(zone.Id, fixture.Editor, Ct)).AssertOk();

			// Assert: with no final dot, which some forms and servers refuse (#89)
			Assert.All(page.Groups.Single(x => x.Type == "NS").Rows, x => Assert.Equal("example.com", x.FullName));
			Assert.Equal(
				[("*.dev", "*.dev.example.com"), ("@", "example.com"), ("_sip._tcp", "_sip._tcp.example.com")],
				page.Groups.Single(x => x.Type == "TXT").Rows.Select(x => (x.Name, x.FullName)));
		}

		[Fact]
		public async Task The_Page_Shows_Warnings_Beside_Their_Records()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			await AddAsync(fixture, zone, "type=CNAME|name=mail|ttl=3600|data=www");
			await AddAsync(fixture, zone, "type=MX|name=|ttl=3600|priority=10|data=mail");

			// Act
			var page = (await ZonePages.ViewAsync(zone.Id, fixture.Editor, Ct)).AssertOk();

			// Assert
			Assert.Equal(["A", "CNAME", "MX", "NS"], page.Groups.Select(x => x.Type));
			Assert.Contains("is a CNAME", Assert.Single(Row(page, "MX").Warnings));
			Assert.Empty(Row(page, "MX").Errors);
			Assert.Empty(Row(page, "A").Warnings);
		}

		[Fact]
		public async Task The_File_And_The_Check_Are_Of_What_Is_Published()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			fixture.Broken.Add("named-checkzone");

			// Act
			var file = (await ZonePages.FileAsync(zone.Id, fixture.Editor, Ct)).AssertOk();
			var check = (await ZonePages.CheckAsync(zone.Id, fixture.Editor, Ct)).AssertOk();

			// Assert
			Assert.Equal(fixture.ZoneText(), file.Text);
			file.Passed.AssertNone();
			Assert.Equal("it is broken", check.Text);
			Assert.False(check.Passed.AssertSome());
		}

		[Fact]
		public async Task Pages_About_A_Zone_That_Does_Not_Exist_Are_Not_Found()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();

			// Act
			var page = await ZonePages.ViewAsync(1, fixture.Editor, Ct);
			var form = await RecordForm.SaveAsync(1, RecordForm.NewId, FormValues.Empty, fixture.Editor, Ct);

			// Assert
			page.AssertFailure().AssertKind(FailureKind.NotFound);
			form.AssertFailure().AssertKind(FailureKind.NotFound);
		}
	}

	public class History
	{
		[Fact]
		public async Task Every_Version_Is_Listed_Newest_First_And_All_But_The_Current_One_Can_Be_Restored()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			await fixture.AddAsync("example.org");
			await AddAsync(fixture, zone, "type=A|name=new|ttl=3600|data=192.0.2.9");
			var ids = (await fixture.HistoryAsync(zone.Id)).Select(x => x.Id).ToList();

			// Act
			var page = (await HistoryPages.ViewAsync(zone.Id, 1, fixture.Editor, Ct)).AssertOk();

			// Assert
			const string Time = "2026-12-19 12:00:00Z";
			Assert.Equal("example.com", page.Name);
			Assert.Equal(
				[
					new(
						"2026121901",
						Time,
						"edit",
						PublishReason.Meaning("edit"),
						$"/zones/{zone.Id}/history/{ids[0]}",
						M.None,
						$"/zones/{zone.Id}/history/{ids[0]}/changes/{ids[1]}",
						M.None),
					new(
						"2026121900",
						Time,
						"import",
						PublishReason.Meaning("import"),
						$"/zones/{zone.Id}/history/{ids[1]}",
						$"/zones/{zone.Id}/history/{ids[1]}/restore",
						M.None,
						M.None),
				],
				page.Versions);
		}

		// only the newest of all is the current one, and the last on a page is compared with the first of the next
		[Fact]
		public async Task Versions_Are_In_Pages_Of_50()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var versions = Enumerable.Range(1, 51)
				.Select(x => new Snapshot(52 - x, zone.Id, (uint)(52 - x), Now, "ddns"))
				.ToImmutableArray();
			var editor = fixture.Editor with { History = (_, _) => R.Wrap(versions).AsTask() };
			var url = $"/zones/{zone.Id}/history";

			// Act
			var first = (await HistoryPages.ViewAsync(zone.Id, 1, editor, Ct)).AssertOk();
			var second = (await HistoryPages.ViewAsync(zone.Id, 2, editor, Ct)).AssertOk();
			var beyond = (await HistoryPages.ViewAsync(zone.Id, int.MaxValue, editor, Ct)).AssertOk();

			// Assert
			Assert.Equal(50, first.Versions.Length);
			Assert.Equal(new(1, M.None, $"{url}?page=2"), first.Pager);
			Assert.Equal($"{url}/2/changes/1", first.Versions[^1].ChangesUrl.AssertSome());
			Assert.Equal(new(2, url, M.None), second.Pager);
			var last = Assert.Single(second.Versions);
			Assert.Equal(("1", $"{url}/1/restore"), (last.Serial, last.RestoreUrl.AssertSome()));
			last.ChangesUrl.AssertNone();
			Assert.Empty(beyond.Versions);
		}

		// undoing many edits made in one go would otherwise mean finding the version before the first of them (#269)
		[Fact]
		public async Task Edits_Made_Close_Together_Are_One_Row_From_Before_The_First_To_The_Last()
		{
			// Arrange: three edits in one run, after another run that is just too long before it
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var editor = WithHistory(
				fixture, zone, (30, "edit"), (20, "edit"), (19, "edit"), (8.9, "edit"), (0, "edit"), (-5, "import"));
			var url = $"/zones/{zone.Id}/history";

			// Act
			var page = (await HistoryPages.ViewAsync(zone.Id, 1, editor, Ct)).AssertOk();

			// Assert
			const string Meaning = "Changes made close together, each within 10 minutes of the one before.";
			page.Run.AssertNone();
			Assert.Equal(
				[
					new(
						"6", "2026-12-19 12:19:00Z to 12:30:00Z", "3 edits", Meaning,
						$"{url}/6", M.None, $"{url}/6/changes/3", $"{url}/6/run"),
					new(
						"3", "2026-12-19 12:00:00Z to 12:08:54Z", "2 edits", Meaning,
						$"{url}/3", $"{url}/3/restore", $"{url}/3/changes/1", $"{url}/3/run"),
					new(
						"1", "2026-12-19 11:55:00Z", "import", PublishReason.Meaning("import"),
						$"{url}/1", $"{url}/1/restore", M.None, M.None),
				],
				page.Versions);
		}

		[Theory]
		[InlineData("ddns")]
		[InlineData("restore")]
		[InlineData("import")]
		[InlineData("provider")]
		[InlineData("heartbeat")]
		public async Task Any_Other_Version_Ends_A_Run_And_Is_Never_In_One(string reason)
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var editor = WithHistory(
				fixture, zone, (5, "edit"), (4, "edit"), (3, reason), (2, reason), (1, "edit"), (0, "edit"));

			// Act
			var page = (await HistoryPages.ViewAsync(zone.Id, 1, editor, Ct)).AssertOk();

			// Assert
			Assert.Equal(["2 edits", reason, reason, "2 edits"], page.Versions.Select(x => x.Reason));
		}

		// a new reason would otherwise show with nothing to say what it means (#289)
		[Fact]
		public void Every_Reason_Has_A_Meaning()
		{
			// Arrange
			var reasons = typeof(PublishReason).GetFields().Select(x => (string)x.GetRawConstantValue()!).ToList();

			// Act
			var meanings = reasons.Select(PublishReason.Meaning).ToList();

			// Assert
			Assert.NotEmpty(meanings);
			Assert.All(meanings, x => x.AssertSome());
			PublishReason.Meaning("something else").AssertNone();
		}

		[Fact]
		public async Task A_Run_That_Passes_Midnight_Shows_Both_Dates()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var editor = WithHistory(fixture, zone, (725, "edit"), (719, "edit"));

			// Act
			var page = (await HistoryPages.ViewAsync(zone.Id, 1, editor, Ct)).AssertOk();

			// Assert
			Assert.Equal("2026-12-19 23:59:00Z to 2026-12-20 00:05:00Z", Assert.Single(page.Versions).Time);
		}

		// each can still be restored alone, and the first is compared with the version before the run
		[Fact]
		public async Task Each_Version_In_A_Run_Can_Be_Listed_From_Any_Of_Them()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var editor = WithHistory(
				fixture, zone, (60, "edit"), (3, "edit"), (2, "edit"), (1, "edit"), (0, "import"));
			var url = $"/zones/{zone.Id}/history";

			// Act
			var page = (await HistoryPages.RunAsync(zone.Id, 3, 1, editor, Ct)).AssertOk();
			var missing = await HistoryPages.RunAsync(zone.Id, 6, 1, editor, Ct);

			// Assert
			Assert.Equal(("3 edits", url), (page.Run.AssertSome(), page.BackUrl));
			Assert.Equal(["4", "3", "2"], page.Versions.Select(x => x.Serial));
			Assert.Equal(
				[$"{url}/4/restore", $"{url}/3/restore", $"{url}/2/restore"],
				page.Versions.Select(x => x.RestoreUrl.AssertSome()));
			Assert.Equal(
				[$"{url}/4/changes/3", $"{url}/3/changes/2", $"{url}/2/changes/1"],
				page.Versions.Select(x => x.ChangesUrl.AssertSome()));
			Assert.All(page.Versions, x => x.RunUrl.AssertNone());
			missing.AssertFailure().AssertKind(FailureKind.NotFound);
		}

		// a run split between two pages would look like two, and restoring the second would undo only half of it
		[Fact]
		public async Task A_Run_Is_Never_Split_Between_Pages_But_Its_Own_List_Has_Them()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var editor = WithHistory(
				fixture, zone, [.. Enumerable.Range(0, 51).Select(x => (100.0 - x, "edit")), (0, "import")]);

			// Act
			var all = (await HistoryPages.ViewAsync(zone.Id, 1, editor, Ct)).AssertOk();
			var first = (await HistoryPages.RunAsync(zone.Id, 52, 1, editor, Ct)).AssertOk();
			var second = (await HistoryPages.RunAsync(zone.Id, 52, 2, editor, Ct)).AssertOk();

			// Assert
			Assert.Equal(["51 edits", "import"], all.Versions.Select(x => x.Reason));
			Assert.False(all.Pager.Show);
			var url = $"/zones/{zone.Id}/history/52/run";
			Assert.Equal(new(1, M.None, $"{url}?page=2"), first.Pager);
			Assert.Equal(new(2, url, M.None), second.Pager);
			Assert.Equal("2", Assert.Single(second.Versions).Serial);
		}

		[Fact]
		public async Task The_File_Is_What_Was_Published_Then()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var published = fixture.ZoneText();
			await AddAsync(fixture, zone, "type=A|name=new|ttl=3600|data=192.0.2.9");

			// Act
			var file = (await HistoryPages.FileAsync(
				zone.Id, await FirstAsync(fixture, zone), fixture.Editor, Ct)).AssertOk();

			// Assert
			Assert.Equal(published, file.Text);
			Assert.NotEqual(fixture.ZoneText(), file.Text);
			Assert.Equal($"/zones/{zone.Id}/history", file.BackUrl);
		}

		[Fact]
		public async Task The_Changes_Are_The_Lines_That_Differ_Between_Two_Versions()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			(await fixture.PublishAsync(SetAddress(zone, "192.0.2.2"))).AssertOk();
			var ids = (await fixture.HistoryAsync(zone.Id)).Select(x => x.Id).ToList();

			// Act
			var page = (await HistoryPages.ChangesAsync(zone.Id, ids[1], ids[0], fixture.Editor, Ct)).AssertOk();
			var same = (await HistoryPages.ChangesAsync(zone.Id, ids[0], ids[0], fixture.Editor, Ct)).AssertOk();

			// Assert
			Assert.Equal(
				"Changes to example.com from serial 2026121900 (2026-12-19 12:00:00Z) "
				+ "to serial 2026121901 (2026-12-19 12:00:00Z)",
				page.Title);
			Assert.Equal(
				[("-", "removed", "www 3600 IN A 192.0.2.1"), ("+", "added", "www 3600 IN A 192.0.2.2")],
				page.Lines.Select(x => (x.Sign, x.Meaning, x.Text)));
			Assert.Equal($"/zones/{zone.Id}/history", page.BackUrl);
			Assert.Empty(same.Lines);
		}

		// what restoring would change is what choosing a version to restore depends on (#124)
		[Fact]
		public async Task The_Form_That_Restores_A_Version_Links_To_How_It_Differs_From_The_Current_One()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			(await fixture.PublishAsync(SetAddress(zone, "192.0.2.2"))).AssertOk();
			var ids = (await fixture.HistoryAsync(zone.Id)).Select(x => x.Id).ToList();

			// Act
			var form = (await HistoryPages.RestorationAsync(zone.Id, ids[1], fixture.Editor, Ct)).AssertOk();

			// Assert
			Assert.Equal($"/zones/{zone.Id}/history/{ids[1]}/changes/{ids[0]}", form.More.AssertSome().Url);
		}

		// the zone file is the same, so nothing is published, but the comments written since would be lost (#136)
		[Fact]
		public async Task Restoring_Only_Comments_Adds_A_Version_So_That_It_Can_Be_Undone()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			(await fixture.PublishAsync(SetAddress(zone, "192.0.2.2"))).AssertOk();
			(await fixture.PublishAsync(SetAddress(zone, "192.0.2.1"))).AssertOk();
			(await fixture.PublishAsync(new EditZone(
				zone.Id, x => x with { Records = [x.Records[0] with { Comment = "precious" }] }, PublishReason.Edit)))
				.AssertOk();
			var before = await fixture.LoadAsync(zone.Id);
			var commented = (await fixture.HistoryAsync(zone.Id)).First();
			fixture.Calls.Clear();

			// Act
			Url(await HistoryPages.RestoreAsync(zone.Id, await FirstAsync(fixture, zone), fixture.Editor, Ct));
			var restored = await fixture.LoadAsync(zone.Id);
			var page = (await HistoryPages.ViewAsync(zone.Id, 1, fixture.Editor, Ct)).AssertOk();
			Url(await HistoryPages.RestoreAsync(zone.Id, commented.Id, fixture.Editor, Ct));
			var undone = await fixture.LoadAsync(zone.Id);

			// Assert
			restored.Records[0].Comment.AssertNone();
			Assert.Equal((before.Serial, "restore"), (restored.Serial, page.Versions[0].Reason));
			page.Versions[0].RestoreUrl.AssertNone();
			Assert.Equal($"/zones/{zone.Id}/history/{commented.Id}/restore", page.Versions[1].RestoreUrl.AssertSome());
			Assert.Equal((before.Serial, "precious"), (undone.Serial, undone.Records[0].Comment.AssertSome()));
			Assert.Empty(fixture.Calls);
		}

		[Fact]
		public async Task Restoring_Brings_Back_Only_The_Records_With_A_Higher_Serial()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			await RecordForm.DeleteAsync(zone.Id, zone.Records[0].Id, fixture.Editor);
			await AddAsync(fixture, zone, "type=A|name=new|ttl=3600|data=192.0.2.9");
			var settings = (await ZoneForms.SettingsAsync(zone.Id, fixture.Editor, Ct)).AssertOk().Form;
			Url(await ZoneForms.SaveSettingsAsync(
				zone.Id, Filled(settings, "default-ttl=300|refresh=7200"), fixture.Editor, Ct));
			var before = await fixture.LoadAsync(zone.Id);
			var first = await FirstAsync(fixture, zone);

			// Act
			var form = (await HistoryPages.RestorationAsync(zone.Id, first, fixture.Editor, Ct)).AssertOk();
			var unchanged = await fixture.LoadAsync(zone.Id);
			var result = await HistoryPages.RestoreAsync(zone.Id, first, fixture.Editor, Ct);

			// Assert
			Assert.Contains("Only the records come back", Assert.Single(form.Warnings));
			Assert.Equal($"/zones/{zone.Id}/history/{first}/restore", form.Url);
			Assert.Equal(before.Serial, unchanged.Serial); // asking changes nothing
			Assert.Equal($"/zones/{zone.Id}", Url(result));
			var after = await fixture.LoadAsync(zone.Id);
			Assert.Equal(zone.Records[0] with { Id = after.Records[0].Id }, Assert.Single(after.Records));
			Assert.Equal(before.Serial + 1, after.Serial);
			Assert.Equal((300u, 7200u), (after.DefaultTtl, after.Soa.Refresh));
			Assert.Contains("www 3600 IN A 192.0.2.1\n", fixture.ZoneText());
			Assert.Equal((after.Serial, "restore"), (await fixture.HistoryAsync(zone.Id))
				.Select(x => (x.Serial, x.Reason)).First());
		}

		// the rules may have changed since it was published, so the records are put straight into the database
		[Fact]
		public async Task A_Version_That_Breaks_Todays_Rules_Is_Refused_And_Says_Which_Record_Is_Wrong()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var old = (await fixture.WriteAsync(tx => SnapshotStore.AddAsync(
				tx,
				zone with
				{
					Serial = 1,
					Records =
					[
						Rec(-1, "ok", "A", "192.0.2.1"),
						Rec(-2, "www", "A", "192.0.2.2") with { Ttl = 7 },
					],
				},
				"text",
				PublishReason.Edit,
				Now,
				Ct))).AssertOk();
			var before = await fixture.StateAsync();

			// Act
			var result = await HistoryPages.RestoreAsync(zone.Id, old.Id, fixture.Editor, Ct);

			// Assert
			Assert.Equal("www A 192.0.2.2: Choose one of the listed TTLs", Assert.Single(Refused(result).Problems));
			Assert.Equal(before, await fixture.StateAsync());
		}

		[Fact]
		public async Task What_The_Checker_Said_Is_Shown_When_It_Refuses_The_Version()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			await AddAsync(fixture, zone, "type=A|name=new|ttl=3600|data=192.0.2.9");
			var before = await fixture.StateAsync();
			fixture.Broken.Add("named-checkzone");

			// Act
			var result = await HistoryPages.RestoreAsync(
				zone.Id, await FirstAsync(fixture, zone), fixture.Editor, Ct);

			// Assert
			Assert.Contains("it is broken", Assert.Single(Refused(result).Problems));
			Assert.Equal(before, await fixture.StateAsync());
		}

		[Fact]
		public async Task Another_Zones_Version_Is_Not_Found()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var other = await fixture.AddAsync("example.org");
			var id = await FirstAsync(fixture, other);

			// Act
			var file = await HistoryPages.FileAsync(zone.Id, id, fixture.Editor, Ct);
			var form = await HistoryPages.RestorationAsync(zone.Id, id, fixture.Editor, Ct);
			var restored = await HistoryPages.RestoreAsync(zone.Id, id, fixture.Editor, Ct);
			var changes = await HistoryPages.ChangesAsync(
				zone.Id, await FirstAsync(fixture, zone), id, fixture.Editor, Ct);

			// Assert
			changes.AssertFailure().AssertKind(FailureKind.NotFound);
			file.AssertFailure().AssertKind(FailureKind.NotFound);
			form.AssertFailure().AssertKind(FailureKind.NotFound);
			restored.AssertFailure().AssertKind(FailureKind.NotFound);
			Assert.Equal(zone.Serial, (await fixture.LoadAsync(zone.Id)).Serial);
		}

		private static async Task<long> FirstAsync(PublishFixture fixture, Zone zone) =>
			(await fixture.HistoryAsync(zone.Id)).Last().Id;

		// newest first, each so many minutes after now. The IDs and serials count down to 1
		private static EditorDeps WithHistory(
			PublishFixture fixture,
			Zone zone,
			params (double Minutes, string Reason)[] versions) =>
			fixture.Editor with
			{
				History = (_, _) => R.Wrap(versions
					.Select((x, i) => new Snapshot(
						versions.Length - i,
						zone.Id,
						(uint)(versions.Length - i),
						Now.AddMinutes(x.Minutes),
						x.Reason))
					.ToImmutableArray()).AsTask(),
			};
	}

	public class ProvidersTests
	{
		[Fact]
		public async Task With_No_Providers_The_List_Says_To_Add_One()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();

			// Act
			var none = (await ProviderPages.ViewAsync(fixture.Editor, Ct)).AssertOk();
			Url(await ProviderPages.AddAsync(ProviderValues("Hetzner", "ns1.first-ns.de"), fixture.Editor));
			var one = (await ProviderPages.ViewAsync(fixture.Editor, Ct)).AssertOk();

			// Assert
			Assert.Equal(["/providers/new"], none.Empty.AssertSome().Actions.Select(x => x.Url));
			one.Empty.AssertNone();
			Assert.Equal(0, Assert.Single(one.Providers).Zones);
		}

		// Hetzner and not the first, because the first doesn't support TSIG (#221)
		[Fact]
		public void The_Providers_To_Add_Are_In_Order_Of_Name_With_Other_Last_And_Hetzner_Chosen()
		{
			var choices = ProviderPages.New(FormValues.Empty).Fields[0].Choices;

			Assert.Equal(
				["1984", "FreeDNS (afraid.org)", "Hetzner", "Hurricane Electric", "Other"],
				choices.Select(x => x.Label));
			Assert.Equal("Hetzner", Assert.Single(choices, x => x.Selected).Label);
		}

		[Fact]
		public async Task Editing_A_Provider_Publishes_Its_Zones()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var id = zone.Providers[0].Provider.Id;
			var form = (await ProviderPages.EditAsync(id, FormValues.Empty, fixture.Editor, Ct)).AssertOk();

			// Act
			var same = await ProviderPages.SaveAsync(id, Filled(form), fixture.Editor, Ct);
			var after = await fixture.LoadAsync(zone.Id);
			var changed = await ProviderPages.SaveAsync(
				id,
				Filled(form, "nameservers=ns9.example.net|notify-ips=192.0.2.1, 2001:db8::1"),
				fixture.Editor,
				Ct);

			// Assert
			Assert.Equal("/providers", Url(same));
			Assert.Equal(zone.Providers[0].Provider, after.Providers[0].Provider, SameDetails);
			Assert.Equal(zone.Providers[0].Key, after.Providers[0].Key);
			Assert.Equal("/providers", Url(changed));
			Assert.Contains("IN NS ns9.example.net.\n", fixture.ZoneText());
			Assert.Contains("also-notify { 192.0.2.1 key \"hetzner-xfr\"; 2001:db8::1 key \"hetzner-xfr\"; };", fixture.ConfText());
			var row = Assert.Single((await ProviderPages.ViewAsync(fixture.Editor, Ct)).AssertOk().Providers);
			Assert.Equal(("Hetzner (TSIG)", "ns9.example.net", 1),
				(row.Name, row.Nameservers, row.Zones));
		}

		[Fact]
		public async Task A_Provider_With_Only_Nameserver_Addresses_Uses_Them_For_Everything()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var id = zone.Providers[0].Provider.Id;
			var form = (await ProviderPages.EditAsync(id, FormValues.Empty, fixture.Editor, Ct)).AssertOk();
			var blank = Filled(form, "ns-addresses=192.0.2.1|transfer-ips=|notify-ips=");
			Url(await ProviderPages.SaveAsync(id, blank, fixture.Editor, Ct));
			var again = (await ProviderPages.EditAsync(id, FormValues.Empty, fixture.Editor, Ct)).AssertOk();

			// Act
			var changed = await ProviderPages.SaveAsync(
				id, Filled(again, "ns-addresses=192.0.2.2 2001:db8::2"), fixture.Editor, Ct);

			// Assert: they stay blank on the form, so that they go on following the nameservers (#67)
			Assert.All(["transfer-ips", "notify-ips"], x => Assert.Equal("", again.Fields.Single(f => f.Key == x).Value));
			Url(changed);
			Assert.Contains("also-notify { 192.0.2.2 key \"hetzner-xfr\"; };", fixture.ConfText());
			Assert.Equal(zone.Serial, (await fixture.LoadAsync(zone.Id)).Serial); // only zones.conf changed (#136)
		}

		[Fact]
		public async Task Each_List_Says_How_To_Separate_Its_Values()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();

			// Act
			var form = (await ProviderPages.EditAsync(
				zone.Providers[0].Provider.Id, FormValues.Empty, fixture.Editor, Ct)).AssertOk();

			// Assert
			var lists = form.Fields.Where(x => x.Kind == FieldKind.Lines).ToList();
			Assert.Equal(4, lists.Count);
			Assert.All(lists, x => Assert.StartsWith("One on each line. ", x.Hint, StringComparison.Ordinal));
		}

		[Fact]
		public async Task A_Provider_That_Is_Refused_Is_Reported_Beside_Its_Fields()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			await fixture.AddAsync();

			// Act
			var unreadable = await ProviderPages.AddAsync(
				Values("kind=Other|name=|nameservers=a!|transfer-ips=1|notify-ips=fe80::1%eth0"), fixture.Editor);
			var invalid = await ProviderPages.AddAsync(
				Values("kind=Other|name=x|nameservers=my_host.example.net"), fixture.Editor);
			var noKind = await ProviderPages.AddAsync(Values("name=x|nameservers=ns.example.net"), fixture.Editor);
			var inUse = await ProviderPages.AddAsync(ProviderValues("Hetzner", "ns.example.net"), fixture.Editor);

			// Assert
			Assert.Equal(["name", "nameservers", "transfer-ips", "notify-ips"], Wrong(unreadable));
			Assert.Equal(["nameservers"], Wrong(invalid));
			Assert.Equal(["kind"], Wrong(noKind));
			Assert.Equal(["name"], Wrong(inUse));
			Assert.Single((await fixture.Editor.Providers(Ct)).AssertOk());
		}

		[Fact]
		public async Task A_Zone_That_Stops_A_Provider_From_Being_Saved_Is_Named()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			var zone = await fixture.AddAsync();
			var id = zone.Providers[0].Provider.Id;
			var form = (await ProviderPages.EditAsync(id, FormValues.Empty, fixture.Editor, Ct)).AssertOk();

			// Act
			var result = await ProviderPages.SaveAsync(id, Filled(form, "nameservers="), fixture.Editor, Ct);

			// Assert
			Assert.Contains("example.com.", Assert.Single(Refused(result).Problems));
		}

		private static bool SameDetails(Provider x, Provider y) =>
			Text(x) == Text(y);

		private static string Text(Provider x) =>
			string.Join(
				' ',
				[x.Id, x.Name, x.Kind, .. x.NsNames, .. x.NsAddresses, .. x.TransferIps, .. x.NotifyIps]);
	}

	public class Import
	{
		[Fact]
		public async Task A_Zone_Is_Shown_First_And_Saved_Only_When_That_Is_Confirmed()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			await fixture.AddAsync("other.example"); // so that there is a provider

			// Act
			var previewed = await SendAsync(fixture, "example.com", FreeDnsAxfr);
			var page = Assert.IsType<Preview<ImportPage>>(previewed.AssertOk()).Page;
			var zonesBefore = (await fixture.Editor.Zones(Ct)).AssertOk().Length;
			var saved = await ImportForm.SendAsync(Confirmed(page), fixture.Editor, Ct);

			// Assert
			Assert.All(
				Rows(page), x => Assert.Equal(x.Id is Some<long>, x.Keep.IsSomeAnd(keep => keep.Selected)));
			Assert.Equal(1, zonesBefore);
			Assert.Equal(["A", "CNAME", "MX", "TXT", "NS"], Types(page));
			Assert.All(Rows(page), x => x.Actions.AssertNone());

			var zone = (await fixture.Editor.Zones(Ct)).AssertOk().Single(x => x.Name == ExampleCom);
			Assert.Equal($"/zones/{zone.Id}", Url(saved));
			Assert.Equal((2026121900u, DnssecState.Off, 14), (zone.Serial, zone.Dnssec, zone.Records.Length));
			Assert.Equal(PublishReason.Import, Assert.Single(await fixture.HistoryAsync(zone.Id)).Reason);
			Assert.Contains("git 900 IN CNAME server.example.com.\n", fixture.ZoneText());
		}

		[Fact]
		public async Task The_Serial_Follows_The_Old_One_Even_If_That_Is_Ahead_Of_Today()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			await fixture.AddAsync("other.example");
			var text = FreeDnsAxfr.Replace("2021091238", "3000000000", StringComparison.Ordinal);

			// Act
			Url(await ConfirmAsync(fixture, await SendAsync(fixture, "example.com", text)));

			// Assert
			Assert.Equal(
				3000000001u,
				(await fixture.Editor.Zones(Ct)).AssertOk().Single(x => x.Name == ExampleCom).Serial);
		}

		[Fact]
		public async Task Only_The_Records_That_Are_Ticked_Are_Imported()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			await fixture.AddAsync("other.example");
			var page = Assert.IsType<Preview<ImportPage>>(
				(await SendAsync(fixture, "example.com", FreeDnsAxfr)).AssertOk()).Page;

			// Act
			var saved = await ImportForm.SendAsync(Confirmed(page, x => x.Name != "git"), fixture.Editor, Ct);

			// Assert
			Url(saved);
			var zone = (await fixture.Editor.Zones(Ct)).AssertOk().Single(x => x.Name == ExampleCom);
			Assert.Equal(13, zone.Records.Length);
			Assert.DoesNotContain(zone.Records, x => x.Name.Value == "git");
		}

		// it would publish an empty zone, and one click unticks them all
		[Fact]
		public async Task An_Import_With_Nothing_Ticked_Is_Refused()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			await fixture.AddAsync("other.example");

			// Act: a browser sends nothing for the boxes
			var result = await SendAsync(fixture, "example.com", FreeDnsAxfr, save: true);

			// Assert
			var page = Assert.IsType<Again<ImportPage>>(result.AssertOk()).Page;
			Assert.Single(page.Form.Problems);
			page.Preview.AssertSome().Save.AssertSome();
			Assert.Single((await fixture.Editor.Zones(Ct)).AssertOk());
		}

		[Fact]
		public async Task A_Record_With_An_Error_Can_Be_Left_Out()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			await fixture.AddAsync("other.example");
			// BIND reads this one: it refuses a whole file for others, such as another record beside a CNAME
			var text = $"{FreeDnsAxfr}\na_b.example.com. 900 IN A 192.0.2.1";

			// Act
			var page = Assert.IsType<Again<ImportPage>>(
				(await SendAsync(fixture, "example.com", text)).AssertOk()).Page;
			var refused = Assert.IsType<Again<ImportPage>>(
				(await ImportForm.SendAsync(Confirmed(page, x => x.Name != "git"), fixture.Editor, Ct)).AssertOk()).Page;
			var zones = (await fixture.Editor.Zones(Ct)).AssertOk().Length;
			var saved = await ImportForm.SendAsync(
				Confirmed(refused, x => x.Name is not ("git" or "a_b")), fixture.Editor, Ct);

			// Assert
			Assert.Equal(["a_b"], Rows(page).Where(x => !x.Errors.IsEmpty).Select(x => x.Name));
			Assert.NotEmpty(page.Preview.AssertSome().Save.AssertSome().Warnings);
			Assert.Equal(["git"], Rows(refused).Where(x => x.Keep.IsSomeAnd(k => !k.Selected)).Select(x => x.Name));
			Assert.Equal(1, zones);
			Url(saved);
		}

		[Fact]
		public async Task A_Record_That_Can_Not_Be_Read_Stops_The_Whole_Import()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			await fixture.AddAsync("other.example");
			var text = $"{FreeDnsAxfr}\nwww2.example.com. 900 IN TXT \"\\255\""; // not UTF-8

			// Act: as if the form that saves had been sent
			var result = await SendAsync(fixture, "example.com", text, save: true);

			// Assert
			var page = Assert.IsType<Again<ImportPage>>(result.AssertOk()).Page;
			page.Preview.AssertSome().Save.AssertNone();
			Assert.All(Rows(page), x => x.Keep.AssertNone());
			Assert.NotEmpty(page.Form.Fields.SelectMany(x => x.Problems));
			Assert.Single((await fixture.Editor.Zones(Ct)).AssertOk());
		}

		[Fact]
		public async Task What_Is_Changed_Is_Shown_Beside_The_Record()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			await fixture.AddAsync("other.example");

			// Act
			var result = await SendAsync(
				fixture, "example.com", FreeDnsAxfr + "\nx.example.com. 700 IN TXT \"a=1\" \"b=2\"");

			// Assert
			var row = Rows(Assert.IsType<Preview<ImportPage>>(result.AssertOk()).Page).Single(x => x.Name == "x");
			Assert.Equal(("5 minutes (300)", "a=1b=2"), (row.Ttl, row.Data));
			Assert.Equal(2, row.Warnings.Length);
		}

		[Theory]
		[InlineData("", "", "name,text")]
		[InlineData("a b", "x", "name")]
		[InlineData("other.example", "x", "name")] // there is one already
		[InlineData("example.com", "$INCLUDE /etc/passwd", "text")]
		[InlineData("example.com", "www.example.com. 900 IN A 192.0.2.1", "")] // no SOA: shown above the fields
		public async Task A_Form_That_Can_Not_Be_Read_Keeps_What_Was_Typed(string name, string text, string fields)
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			await fixture.AddAsync("other.example");

			// Act
			var result = await SendAsync(fixture, name, text);

			// Assert
			var page = Assert.IsType<Again<ImportPage>>(result.AssertOk()).Page;
			var wrong = page.Form.Fields.Where(x => !x.Problems.IsEmpty).Select(x => x.Key);
			Assert.Equal(fields, string.Join(',', wrong));
			Assert.Equal(fields.Length == 0, page.Form.Problems.Length == 1);
			Assert.Equal(text, page.Form.Fields.Single(x => x.Key == "text").Value);
			page.Preview.AssertNone();
		}

		[Fact]
		public async Task What_The_Tool_Says_Is_Shown_When_It_Refuses_The_File()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			await fixture.AddAsync("other.example");
			fixture.Broken.Add("named-compilezone");

			// Act
			var result = await SendAsync(fixture, "example.com", FreeDnsAxfr);

			// Assert
			var page = Assert.IsType<Again<ImportPage>>(result.AssertOk()).Page;
			Assert.Equal(["it is broken"], page.Form.Fields.Single(x => x.Key == "text").Problems);
		}

		[Fact]
		public async Task The_Preview_Says_If_Bind_Would_Refuse_The_Zone()
		{
			// Arrange
			using var fixture = await PublishFixture.CreateAsync();
			await fixture.AddAsync("other.example");
			fixture.Broken.Add("named-checkzone");

			// Act
			var result = await SendAsync(fixture, "example.com", FreeDnsAxfr);

			// Assert
			var page = Assert.IsType<Again<ImportPage>>(result.AssertOk()).Page;
			Assert.Equal(["it is broken"], page.Form.Problems);
			page.Preview.AssertSome().Save.AssertSome(); // what BIND says names the record, which can be unticked
		}

		private static Task<Result<Submitted<ImportPage>>> SendAsync(
			PublishFixture fixture,
			string name,
			string text,
			bool save = false) =>
			ImportForm.SendAsync(
				new(ImmutableDictionary<string, string>.Empty
					.Add("name", name)
					.Add("providers", "1")
					.Add("text", text)
					.Add("save", save ? "yes" : "")),
				fixture.Editor,
				Ct);

		private static Task<Result<Submitted<ImportPage>>> ConfirmAsync(
			PublishFixture fixture,
			Result<Submitted<ImportPage>> previewed) =>
			ImportForm.SendAsync(
				Confirmed(Assert.IsType<Preview<ImportPage>>(previewed.AssertOk()).Page), fixture.Editor, Ct);

		// what a browser would send: the form, and the boxes that belong to it
		private static FormValues Confirmed(ImportPage page, Func<RecordRow, bool>? keep = null) =>
			Filled(page.Preview.AssertSome().Save.AssertSome()).With(new(ImmutableDictionary<string, string>.Empty.Add(
				ImportForm.Keep,
				string.Join(
					',',
					Rows(page).Where(keep ?? (_ => true)).Select(x => x.Keep.Map(k => k.Value)).Values()))));

		private static IEnumerable<string> Types(ImportPage page) =>
			page.Preview.AssertSome().Groups.Select(x => x.Type);

		private static IEnumerable<RecordRow> Rows(ImportPage page) =>
			page.Preview.AssertSome().Groups.SelectMany(x => x.Rows);
	}

	private static Task<Result<Submitted<ZonePage>>> AddAsync(PublishFixture fixture, Zone zone, string fields) =>
		RecordForm.SaveAsync(zone.Id, RecordForm.NewId, Values(fields), fixture.Editor, Ct);

	// "a=1|b=2"
	private static FormValues Values(string fields) =>
		new(fields.Split('|').Select(x => x.Split('=', 2)).ToImmutableDictionary(x => x[0], x => x[1]));

	private static FormValues ProviderValues(string name, string nameserver) =>
		Values($"kind=Other|name={name}|nameservers={nameserver}|transfer-ips=192.0.2.53");

	private static async Task SeeHomeAsync(PublishFixture fixture) =>
		(await fixture.WriteAsync(tx => HomeIpStore.ReplaceAsync(
			tx, IPAddress.Parse("8.8.8.8"), PublishFixture.Now, Ct))).AssertOk();

	private static (string Address, string Ttl) AddressAndTtl(FormModel form) =>
		(form.Fields.Single(x => x.Key == "data").Value, form.Fields.Single(x => x.Key == "ttl").Value);

	// a browser doesn't send a box that isn't ticked
	private static FormValues Without(FormValues values, string key) =>
		new(values.Values.Remove(key));

	// what a browser would send, with some fields changed
	private static FormValues Filled(FormModel form, string changes = "")
	{
		var sent = form.Fields.ToImmutableDictionary(
			x => x.Key,
			x => x.Kind == FieldKind.Ticks
				? string.Join(',', x.Choices.Where(c => c.Selected).Select(c => c.Value))
				: x.Value);
		return new(changes.Length == 0 ? sent : sent.SetItems(Values(changes).Values));
	}

	private static IEnumerable<bool> Ticks(FormModel form) =>
		form.Fields.Single(x => x.Key == "nameservers").Choices.Select(x => x.Selected);

	private static FormModel Open(Result<ZonePage> result)
	{
		var page = result.AssertOk();
		return page.Add is Some<FormModel>(var add)
			? add
			: Assert.Single(page.Groups.SelectMany(x => x.Rows).Select(x => x.Form).Values());
	}

	private static string Url<T>(Result<Submitted<T>> result) =>
		Assert.IsType<Done<T>>(result.AssertOk()).Url;

	private static FormModel Refused(Result<Submitted<FormModel>> result) =>
		Assert.IsType<Again<FormModel>>(result.AssertOk()).Page;

	private static FormModel Refused(Result<Submitted<SettingsPage>> result) =>
		Assert.IsType<Again<SettingsPage>>(result.AssertOk()).Page.Form;

	private static FormModel Refused(Result<Submitted<ZonePage>> result) =>
		Assert.IsType<Again<ZonePage>>(result.AssertOk()).Page.Add.AssertSome();

	private static IEnumerable<string> Wrong(Result<Submitted<FormModel>> result) =>
		Wrong(Refused(result));

	private static IEnumerable<string> Wrong(Result<Submitted<SettingsPage>> result) =>
		Wrong(Refused(result));

	private static IEnumerable<string> Wrong(FormModel form) =>
		form.Fields.Where(x => !x.Problems.IsEmpty).Select(x => x.Key);

	private static RecordRow Row(ZonePage page, string type) =>
		Assert.Single(page.Groups.Single(x => x.Type == type).Rows);
}
