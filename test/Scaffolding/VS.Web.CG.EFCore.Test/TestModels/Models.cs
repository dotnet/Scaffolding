// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore.Test.TestModels
{
    /*
        Category  --(one)----(many)-->   Product  [foreign key on Product] [Read from right to left for many to one relation :-)]
        Customer  --(zero)---(one)--->   CustomerDetails [Independent Association]
        Order --has---> Customer [Foreign key relation]
    */

    public class Product
    {
        public int ProductId { get; set; }

        public string ProductName { get; set; }

        public int CategoryId { get; set; }

        public Category Category { get; set; } // Navigation

        public EnumType EnumProperty { get; set; }

        public EnumFlagsType EnumFlagsProperty { get; set; }

        [ScaffoldColumn(true)]
        public string ExplicitScaffoldProperty { get; set; }

        [ScaffoldColumn(false)]
        public int ScaffoldFalseProperty { get; set; }

        //[ReadOnly(true)]
        public string ReadOnlyProperty { get; set; }

        [DataType(DataType.MultilineText)]
        public string DataTypeAttributeProperty { get; set; }
    }

    public class CategoryBase
    {
        [Required]
        public string CategoryName { get; set; }
    }

    public class Category : CategoryBase
    {
        public int CategoryId { get; set; }

        public ICollection<Product> Products { get; set; }
    }

    public class Customer
    {
        public int CustomerId { get; set; }

        public string CustomerName { get; set; }

        public CustomerDetails CustomerDetails { get; set; } //Independent Association
    }

    public class CustomerDetails
    {
        public int CustomerDetailsId { get; set; }

        public string Details { get; set; }
    }

    public class OwnedPost
    {
        private readonly ICollection<OwnedTag> _fieldTags = new List<OwnedTag>();
        internal const string FieldTagsName = nameof(_fieldTags);

        public int OwnedPostId { get; set; }

        public ICollection<OwnedTag> Tags { get; set; }

        public ICollection<PostLabel> Labels { get; set; }

        [ScaffoldColumn(false)]
        public ICollection<PostLabel> HiddenLabels { get; set; }

        public PostHeader Header { get; set; }
    }

    public class OwnedTag
    {
        private string _internalText = string.Empty;
        internal const string InternalTextName = nameof(_internalText);

        public string Name { get; set; }

        internal string ReadInternalText() => _internalText;
    }

    public class PostLabel
    {
        public int PostLabelId { get; set; }

        [Required]
        public string Text { get; set; }

        public ICollection<OwnedPost> Posts { get; set; }
    }

    public class PostHeader
    {
        public int PostHeaderId { get; set; }

        public int OwnedPostId { get; set; }

        [Required]
        public string Title { get; set; }
    }

    public class Order
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int OrderId { get; set; }

        public string OrderName { get; set; }

        public int CustomerId { get; set; }

        public Customer Customer { get; set; }
    }

    public enum EnumType
    {
        Value1,
        Value2
    }

    [Flags]
    public enum EnumFlagsType
    {
        Flag1 = 1,
        Flag2 = 2
    }
}
