// Copyright (c) 2026 MinamiChiwa（南千和）; MIT.
using System.Text;
using MabiTool.Providers.TwObservation.ItemCatalog;
using Xunit;
namespace MabiTool.InventoryCatalog.Tests;
public sealed class CatalogTests
{
    private static readonly IReadOnlyDictionary<string,IReadOnlyList<string>> Fields=new Dictionary<string,IReadOnlyList<string>>{["Consumable"]=["Id","DisplayName","FlavorText"],["EquipmentTool"]=["Id","DisplayName","FlavorText","EquipmentToolTypeSheetId","InstrumentType"],["Equipment"]=["Id","DisplayName","FlavorText"],["AquariumFish"]=["Id","DisplayName","FlavorText"]};
    [Fact] public void DifferentIndexLayoutsPreserveSameIdAcrossCategoriesAndInstrumentEvidence()
    {
        var fixture=Resource();var entries=ClientItemCatalogExtractor.Decode(fixture.Meta,fixture.Text,fixture.Data,new byte[4],Fields,default,out var excluded,out var categories);
        Assert.Empty(excluded);Assert.Equal(4,entries.Count);Assert.Equal(4,entries.Count(e=>e.Type.TypeId.Value==7));Assert.Equal("鱼",entries.Single(e=>e.Type.Category=="AquariumFish").DisplayName);
        var instrument=entries.Single(e=>e.Type.Category=="EquipmentTool");Assert.True(instrument.IsInstrument);Assert.Equal(99UL,instrument.InstrumentTypeId!.Value.Value);Assert.Equal("琴",instrument.DisplayName);Assert.Equal("剑",entries.Single(e=>e.Type.Category=="Equipment").DisplayName);
        Assert.False(categories.Single(c=>c.Category=="MusicNoteItem").Supported);
    }
    [Fact] public void BodyPrefixCannotReadAcrossNextRowOrTableBoundary()
    {
        // 正文被截断：越界的表不读出任何行，只停用这一类并写明原因，其他类照常读出；元数据被截断时整体失败。
        var fixture=Resource();var entries=ClientItemCatalogExtractor.Decode(fixture.Meta,fixture.Text,fixture.Data[..3],new byte[4],Fields,default,out _,out var categories);
        Assert.Equal(new[]{"Consumable","Equipment"},entries.Select(e=>e.Type.Category).Order());
        Assert.All(categories.Where(c=>c.Category is "EquipmentTool" or "AquariumFish"),c=>{Assert.False(c.Supported);Assert.Equal(0,c.Entries);Assert.StartsWith("客户端表结构与已核对的不符",c.Reason);});
        Assert.Equal(2,categories.Count(c=>c.Category is "EquipmentTool" or "AquariumFish"));
        Assert.Throws<InvalidDataException>(()=>ClientItemCatalogExtractor.Decode(fixture.Meta[..^1],fixture.Text,fixture.Data,new byte[4],Fields,default,out _,out _));
    }
    [Fact] public void HousingIndexIsReadWithOrWithoutItsExtraKeyAndAnUnrecognisedIndexDisablesOnlyItsCategory()
    {
        var fields=new Dictionary<string,IReadOnlyList<string>>{["HousingProp"]=["Id","DisplayName","FlavorText"],["Bag"]=["Id","DisplayName","FlavorText"]};
        static byte[] Ids(params uint[] ids)=>ids.SelectMany(BitConverter.GetBytes).ToArray();
        // 2026-12-16 更新后的布局每行只有类型 ID；更新前类型 ID 后带一个变长附加键（这里是 300 与 5）。
        foreach(var housing in new byte[][]{Ids(11,12),[..BitConverter.GetBytes(11u),0xAC,0x02,..BitConverter.GetBytes(12u),5]})
        {
            var fixture=Sheets(("HousingProp",housing),("Bag",Ids(21,22)));
            var entries=ClientItemCatalogExtractor.Decode(fixture.Meta,fixture.Text,fixture.Data,new byte[4],fields,default,out _,out var categories);
            Assert.Equal(new[]{(11UL,"椅"),(12UL,"桌"),(21UL,"包"),(22UL,"袋")},entries.Select(e=>(e.Type.TypeId.Value,e.DisplayName)).Order());
            Assert.True(categories.Single(c=>c.Category=="HousingProp").Supported);
        }
        // 索引块既不是只有类型 ID、也不是已核对过的附加键结构：只停用这一类并写明原因，其他类照常读出。
        var odd=Sheets(("HousingProp",Ids(11,12)),("Bag",Ids(21,0,22)));
        var rest=ClientItemCatalogExtractor.Decode(odd.Meta,odd.Text,odd.Data,new byte[4],fields,default,out _,out var states);
        Assert.Equal(new[]{"椅","桌"},rest.Select(e=>e.DisplayName).Order());
        var bag=states.Single(c=>c.Category=="Bag");Assert.False(bag.Supported);Assert.StartsWith("客户端表结构与已核对的不符",bag.Reason);
    }
    [Fact] public void CancelledDecodeDoesNotPublishPartialEntries()
    {
        var fixture=Resource();using var cancellation=new CancellationTokenSource();cancellation.Cancel();Assert.Throws<OperationCanceledException>(()=>ClientItemCatalogExtractor.Decode(fixture.Meta,fixture.Text,fixture.Data,new byte[4],Fields,cancellation.Token,out _,out _));
    }
    [Fact] public void DisplayNamesRetainRawInputAndRejectUnresolvedTokens()
    {
        var strings=new Dictionary<string,IReadOnlyDictionary<string,string>>{["Common"]=new Dictionary<string,string>{["NoRichText_RuneTierFormat"]="{0}阶"}};
        Assert.Equal("2阶符文",ClientItemCatalogExtractor.DisplayName("<color=#123456>%RuneTier, Season1, 2%符文</color>",strings));
        Assert.ThrowsAny<Exception>(()=>ClientItemCatalogExtractor.DisplayName("%Unknown, token%",strings));
    }
    /// <summary>每张表两行，行正文只有名称偏移；<paramref name="tables"/> 给出表名与索引块。</summary>
    private static (byte[] Meta,byte[] Text,byte[] Data) Sheets(params (string Name,byte[] Block)[] tables)
    {
        using var text=new MemoryStream();int Text(string value){var at=(int)text.Position;var bytes=Encoding.UTF8.GetBytes(value);text.WriteByte((byte)bytes.Length);text.Write(bytes);text.WriteByte(0);return at;}
        var rowNames=new Dictionary<string,string[]>{["HousingProp"]=["椅","桌"],["Bag"]=["包","袋"]};
        var tableNames=tables.Select(t=>Text(t.Name)).ToArray();
        using var data=new MemoryStream();foreach(var t in tables)foreach(var name in rowNames[t.Name])data.WriteByte((byte)Text(name));
        using var meta=new MemoryStream();void Var(uint n){while(n>=128){meta.WriteByte((byte)(n|128));n>>=7;}meta.WriteByte((byte)n);}Var((uint)tables.Length);
        for(var i=0;i<tables.Length;i++){Var((uint)tableNames[i]);Var(0);Var(2);Var((uint)tables[i].Block.Length);Var(2);}
        foreach(var _ in tables){Var(1);Var(1);}foreach(var t in tables)meta.Write(t.Block);
        return(meta.ToArray(),text.ToArray(),data.ToArray());
    }
    private static (byte[] Meta,byte[] Text,byte[] Data) Resource()
    {
        using var text=new MemoryStream();int Text(string value){var at=(int)text.Position;var bytes=Encoding.UTF8.GetBytes(value);text.WriteByte((byte)bytes.Length);text.Write(bytes);text.WriteByte(0);return at;}
        var tableNames=new[]{Text("Consumable"),Text("Equipment"),Text("EquipmentTool"),Text("Instrument"),Text("AquariumFish")};var names=new[]{Text("药"),Text("剑"),Text("琴"),Text("鱼")};
        using var data=new MemoryStream();data.WriteByte((byte)names[1]);data.WriteByte(0);data.WriteByte((byte)names[2]);data.WriteByte(0);using(var w=new BinaryWriter(data,Encoding.UTF8,true)){w.Write((uint)42);w.Write((uint)99);}data.WriteByte((byte)names[3]);data.WriteByte(0);
        var blocks=new byte[5][];using(var b=new MemoryStream()){using(var w=new BinaryWriter(b,Encoding.UTF8,true)){w.Write((uint)7);w.Write((byte)names[0]);w.Write((byte)0);}blocks[0]=b.ToArray();}
        blocks[1]=BitConverter.GetBytes((uint)7);blocks[2]=BitConverter.GetBytes((uint)7);blocks[3]=BitConverter.GetBytes((uint)99);blocks[4]=BitConverter.GetBytes((uint)7);
        using var meta=new MemoryStream();void Var(uint n){while(n>=128){meta.WriteByte((byte)(n|128));n>>=7;}meta.WriteByte((byte)n);}Var(5);
        var sizes=new uint[]{0,2,10,0,2};
        for(var i=0;i<5;i++){Var((uint)tableNames[i]);Var(0);Var(1);Var((uint)blocks[i].Length);Var(sizes[i]);}
        foreach(var size in sizes)Var(size);foreach(var block in blocks)meta.Write(block);
        return(meta.ToArray(),text.ToArray(),data.ToArray());
    }
}
