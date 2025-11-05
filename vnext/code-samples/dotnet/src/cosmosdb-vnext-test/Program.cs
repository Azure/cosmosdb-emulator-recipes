﻿// Program.cs
using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using Microsoft.Azure.Cosmos;
using Newtonsoft.Json;

public class TestDocument
{
    [JsonProperty("id")]
    public string Id { get; set; }

    [JsonProperty("queryfield")]
    public string Queryfield { get; set; }

    [JsonProperty("pk")]
    public string PartitionKey { get; set; }  // This property must match the partition key path without leading slash

    [JsonProperty("city")]
    public string City { get; set; }
}

public class CosmosDbDemo
{
    // Update these constants with your own Cosmos DB endpoint and key
    private const string EndpointUrl = "http://localhost:8082";  // Use your actual endpoint and match protocol (http/https)
    private const string PrimaryKey = "C2y6yDjf5/R+ob0N8A7Cgv30VRDJIWEHLM+4QDU5DE2nQ9nDuVTqobD4b8mGGyPMbIZnqyMsEcaGQy67XIw/Jw==";
    
    private CosmosClient cosmosClient;

    public static async Task Main(string[] args)
    {
        try
        {
            Console.WriteLine("Beginning CosmosDB Demo...");
            var demo = new CosmosDbDemo();
            await demo.RunDemoAsync();
            Console.WriteLine("Demo completed successfully!");
        }
        catch (CosmosException ex)
        {
            Console.WriteLine($"Cosmos DB Error: {ex.StatusCode} - {ex.Message}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error: {ex.Message}");
        }
        
        Console.WriteLine("Press any key to exit...");
        Console.ReadKey();
    }

    public CosmosDbDemo()
    {
        // Configure the connection to Cosmos DB
        // For local emulator, we need to configure TLS/SSL validation
        cosmosClient = new CosmosClient(EndpointUrl, PrimaryKey, new CosmosClientOptions
        {
            ConnectionMode = ConnectionMode.Gateway,
            HttpClientFactory = () => new System.Net.Http.HttpClient(new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (sender, cert, chain, sslPolicyErrors) => true
            })
        });

        /*
        CosmosClientOptions options = new ()
        {
            HttpClientFactory = () => new HttpClient(new HttpClientHandler()
            {
                ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
            }),
            ConnectionMode = ConnectionMode.Gateway,
        };

        cosmosClient = new(
            accountEndpoint: "https://localhost:8081/",
            authKeyOrResourceToken: "C2y6yDjf5/R+ob0N8A7Cgv30VRDJIWEHLM+4QDU5DE2nQ9nDuVTqobD4b8mGGyPMbIZnqyMsEcaGQy67XIw/Jw==",
            clientOptions: options
        );
        */
    }

    private async Task RunDemoAsync()
    {
        // Create a unique database name and container name
        string databaseName = $"db-{Guid.NewGuid():N}";
        string containerName = $"container-{Guid.NewGuid():N}";
        
        Console.WriteLine($"Creating database: {databaseName}");
        Database database = await CreateDatabaseAsync(databaseName);
        
        Console.WriteLine($"Creating container: {containerName}");
        Container container = await CreateContainerAsync(database, containerName);
        
        // Create documents with different partition keys
        string partitionKey1 = "p1";
        string partitionKey2 = "p2";
        
        Console.WriteLine("Creating documents...");
        TestDocument document1 = await CreateDocumentAsync(container, "document1", "field1", partitionKey1, "Seattle");
        TestDocument document2 = await CreateDocumentAsync(container, "document2", "field2", partitionKey2, "Portland");

        Console.WriteLine("Reading all documents unchanged...");
        await QueryAllDocumentsAsync(container);

        Console.WriteLine("\nUpdating document...");
        await UpdateDocumentAndVerifyAsync(container, "document1", partitionKey1, null); //"Chicago"

        Console.WriteLine("\nUpsert new document...");
        await UpsertDocumentAndVerifyAsync(container, "document3", "field1", partitionKey2, "New Orleans");

        Console.WriteLine("\nUpsert existing document...");
        await UpsertDocumentAndVerifyAsync(container, "document2", "field1", partitionKey2, "Miami");
        
        Console.WriteLine("Reading documents with partition key filter...");
        await QueryDocumentsByPartitionKeyAsync(container, partitionKey1);
        
        Console.WriteLine("Reading all documents...");
        await QueryAllDocumentsAsync(container);

        Console.WriteLine("\nQuerying documents with order by...");
        await QueryDocumentsWithOrderByAsync(container);

        Console.WriteLine("\nDeleting document...");
        await DeleteDocumentAndVerifyAsync(container, "document1", partitionKey1);

        Console.WriteLine("\nRunning Change Feed Demo...");
        await RunChangeFeedDemoAsync(container);

        Console.WriteLine("\nRunning Patch Operations Demo...");
        await RunPatchOperationsDemoAsync(container);

        Console.WriteLine("Cleaning up...");
        await database.DeleteAsync();
    }

    private async Task<Database> CreateDatabaseAsync(string databaseName)
    {
        // Create a new database
        DatabaseResponse databaseResponse = await cosmosClient.CreateDatabaseIfNotExistsAsync(databaseName);
        Console.WriteLine($"Database created with status: {databaseResponse.StatusCode}");
        return databaseResponse.Database;
    }

    private async Task<Container> CreateContainerAsync(Database database, string containerName)
    {
        // Create a new container with hierarchical partition keys
        ContainerProperties containerProperties = new ContainerProperties
        {
            Id = containerName,
            PartitionKeyPaths = new List<string> { "/pk", "/queryfield" }  // Hierarchical partition key
        };

        ContainerResponse containerResponse = await database.CreateContainerIfNotExistsAsync(containerProperties);
        Console.WriteLine($"Container created with hierarchical partition keys - Status: {containerResponse.StatusCode}");
        return containerResponse.Container;
    }

    private async Task<TestDocument> CreateDocumentAsync(Container container, string id, string queryField, string partitionKey, string city)
    {
        TestDocument document = new TestDocument
        {
            Id = id,
            Queryfield = queryField,
            PartitionKey = partitionKey,
            City = city
        };

        // Create hierarchical partition key
        PartitionKey hierarchicalPK = new PartitionKeyBuilder()
            .Add(partitionKey)
            .Add(queryField)
            .Build();

        ItemResponse<TestDocument> response = await container.CreateItemAsync(document, hierarchicalPK);
        Console.WriteLine($"Created document {id} with hierarchical partition key [{partitionKey}, {queryField}] - Status: {response.StatusCode}");
        return document;
    }

    private async Task UpdateDocumentAndVerifyAsync(Container container, string id, string partitionKey, string newCity)
    {
        Console.WriteLine($"Updating document {id} with new city: {newCity}");
        
        try
        {
            // We need to determine the queryfield value to build the correct hierarchical partition key
            // First, let's query for the document to get its current queryfield value
            string sqlQuery = "SELECT * FROM c WHERE c.id = @id AND c.pk = @pk";
            QueryDefinition queryDefinition = new QueryDefinition(sqlQuery)
                .WithParameter("@id", id)
                .WithParameter("@pk", partitionKey);
            
            TestDocument existingDocument = null;
            using (var iterator = container.GetItemQueryIterator<TestDocument>(queryDefinition))
            {
                var response = await iterator.ReadNextAsync();
                existingDocument = response.FirstOrDefault();
            }
            
            if (existingDocument == null)
            {
                Console.WriteLine($"Document with id {id} not found!");
                return;
            }
            
            Console.WriteLine($"Retrieved document: Id={existingDocument.Id}, City={existingDocument.City}, Queryfield={existingDocument.Queryfield}");
            
            // Create hierarchical partition key using existing values
            PartitionKey hierarchicalPK = new PartitionKeyBuilder()
                .Add(partitionKey)
                .Add(existingDocument.Queryfield)
                .Build();
            
            // Update the property
            existingDocument.City = null;
            existingDocument.Queryfield = null;
            
            // Replace the item with the updated document
            ItemResponse<TestDocument> updateResponse = await container.ReplaceItemAsync(
                item: existingDocument,
                id: id,
                partitionKey: hierarchicalPK
            );
            
            Console.WriteLine($"Updated document - Status: {updateResponse.StatusCode}");
            
            // Query to verify the update (since queryfield is now null, we need to find it differently)
            Console.WriteLine("Verifying update by querying the document:");
            string verifyQuery = "SELECT * FROM c WHERE c.id = @id AND c.pk = @pk";
            QueryDefinition verifyQueryDef = new QueryDefinition(verifyQuery)
                .WithParameter("@id", id)
                .WithParameter("@pk", partitionKey);
            
            using (var iterator = container.GetItemQueryIterator<TestDocument>(verifyQueryDef))
            {
                var response = await iterator.ReadNextAsync();
                var updatedDocument = response.FirstOrDefault();
                if (updatedDocument != null)
                {
                    Console.WriteLine($"Verified document: Id={updatedDocument.Id}, City={updatedDocument.City}, Queryfield={updatedDocument.Queryfield}");
                }
            }
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            Console.WriteLine($"Document with id {id} not found!");
        }
    }

    private async Task UpsertDocumentAndVerifyAsync(Container container, string id, string queryField, string partitionKey, string city)
    {
        Console.WriteLine($"Upserting document {id} with hierarchical partition key [{partitionKey}, {queryField}]");
        
        try
        {
            // Create a new document or update existing one
            TestDocument document = new TestDocument
            {
                Id = id,
                Queryfield = queryField,
                PartitionKey = partitionKey,
                City = city
            };
            
            // Create hierarchical partition key
            PartitionKey hierarchicalPK = new PartitionKeyBuilder()
                .Add(partitionKey)
                .Add(queryField)
                .Build();
            
            // Upsert the document (creates if doesn't exist, or replaces if it does)
            ItemResponse<TestDocument> upsertResponse = await container.UpsertItemAsync(
                item: document,
                partitionKey: hierarchicalPK               
            );
            
            Console.WriteLine($"Upserted document - Status: {upsertResponse.StatusCode}");
            
            // Verify the upsert by reading the document
            Console.WriteLine("Verifying upsert by reading the document:");
            ItemResponse<TestDocument> verifyResponse = await container.ReadItemAsync<TestDocument>(
                id: id,
                partitionKey: hierarchicalPK
            );
            
            TestDocument upsertedDocument = verifyResponse.Resource;
            Console.WriteLine($"Verified document: Id={upsertedDocument.Id}, Queryfield={upsertedDocument.Queryfield}, " +
                            $"PartitionKey={upsertedDocument.PartitionKey}, City={upsertedDocument.City}");
        }
        catch (CosmosException ex)
        {
            Console.WriteLine($"Error upserting document: {ex.StatusCode} - {ex.Message}");
        }
    }

    private async Task DeleteDocumentAndVerifyAsync(Container container, string id, string partitionKey)
    {
        Console.WriteLine($"Deleting document {id} with partition key {partitionKey}");
        
        try
        {
            // First find the document to get its queryfield value for the hierarchical partition key
            string sqlQuery = "SELECT * FROM c WHERE c.id = @id AND c.pk = @pk";
            QueryDefinition queryDefinition = new QueryDefinition(sqlQuery)
                .WithParameter("@id", id)
                .WithParameter("@pk", partitionKey);
            
            TestDocument documentToDelete = null;
            using (var iterator = container.GetItemQueryIterator<TestDocument>(queryDefinition))
            {
                var response = await iterator.ReadNextAsync();
                documentToDelete = response.FirstOrDefault();
            }
            
            if (documentToDelete == null)
            {
                Console.WriteLine($"Document with id {id} not found!");
                return;
            }
            
            // Create hierarchical partition key
            PartitionKey hierarchicalPK = new PartitionKeyBuilder()
                .Add(partitionKey)
                .Add(documentToDelete.Queryfield)
                .Build();
            
            // Delete the document
            ItemResponse<TestDocument> deleteResponse = await container.DeleteItemAsync<TestDocument>(
                id: id,
                partitionKey: hierarchicalPK
            );
            
            Console.WriteLine($"Deleted document - Status: {deleteResponse.StatusCode}");
            
            // Verify deletion by attempting to read the document (should fail)
            Console.WriteLine("Verifying deletion by attempting to read the document:");
            try
            {
                ItemResponse<TestDocument> verifyResponse = await container.ReadItemAsync<TestDocument>(
                    id: id,
                    partitionKey: hierarchicalPK
                );
                
                // If we get here, deletion failed
                Console.WriteLine("Warning: Document still exists after deletion attempt!");
            }
            catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                Console.WriteLine("Verified: Document was successfully deleted (not found anymore)");
            }
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            Console.WriteLine($"Document with id {id} not found!");
        }
        catch (CosmosException ex)
        {
            Console.WriteLine($"Error deleting document: {ex.StatusCode} - {ex.Message}");
        }
    }

    private async Task QueryDocumentsByPartitionKeyAsync(Container container, string partitionKey)
    {
        Console.WriteLine($"Querying documents with primary partition key: {partitionKey}");
        
        // Query documents using SQL with partition key filter (works with hierarchical keys)
        string sqlQuery = "SELECT * FROM c WHERE c.pk = @pk";
        QueryDefinition queryDefinition = new QueryDefinition(sqlQuery)
            .WithParameter("@pk", partitionKey);
        
        int count = 0;
        using (var iterator = container.GetItemQueryIterator<TestDocument>(queryDefinition))
        {
            while (iterator.HasMoreResults)
            {
                foreach (var document in await iterator.ReadNextAsync())
                {
                    Console.WriteLine($"Found document: Id={document.Id}, Queryfield={document.Queryfield}, PartitionKey={document.PartitionKey}, City={document.City}");
                    count++;
                }
            }
        }
        
        Console.WriteLine($"Found {count} document(s) with primary partition key {partitionKey}");
    }

    private async Task QueryAllDocumentsAsync(Container container)
    {
        Console.WriteLine("Querying all documents...");
        
        string sqlQuery = "SELECT * FROM c";
        var queryDefinition = new QueryDefinition(sqlQuery);
        
        int count = 0;
        using (var iterator = container.GetItemQueryIterator<TestDocument>(queryDefinition))
        {
            while (iterator.HasMoreResults)
            {
                foreach (var document in await iterator.ReadNextAsync())
                {
                    Console.WriteLine($"Found document: Id={document.Id}, Queryfield={document.Queryfield}, PartitionKey={document.PartitionKey}, City={document.City}");
                    count++;
                }
            }
        }
        
        Console.WriteLine($"Found {count} document(s) in total");
    }

    private async Task QueryDocumentsWithOrderByAsync(Container container)
    {
        Console.WriteLine("\nQuerying documents ordered by City...");
        
        string sqlQuery = "SELECT * FROM c WHERE c.pk = @pk ORDER BY c.City";
        var queryDefinition = new QueryDefinition(sqlQuery)
            .WithParameter("@pk", "p1");
        var queryOptions = new QueryRequestOptions { MaxItemCount = 10 };
        
        int count = 0;
        
        Console.WriteLine("Results in ascending order by City:");
        using (var iterator = container.GetItemQueryIterator<TestDocument>(
            queryDefinition, 
            requestOptions: queryOptions))
        {
            while (iterator.HasMoreResults)
            {
                var response = await iterator.ReadNextAsync();             
                foreach (var document in response)
                {
                    Console.WriteLine($"Found document: Id={document.Id}, City={document.City}, PartitionKey={document.PartitionKey}");
                    count++;
                }
            }
        }
        
        Console.WriteLine($"Found {count} document(s) in total");
       
        // Also demonstrate descending order
        count = 0;
        
        Console.WriteLine("\nResults in descending order by City:");
        sqlQuery = "SELECT * FROM c WHERE c.pk = @pk ORDER BY c.City DESC";
        queryDefinition = new QueryDefinition(sqlQuery)
            .WithParameter("@pk", "p1");
        
        using (var iterator = container.GetItemQueryIterator<TestDocument>(
            queryDefinition, 
            requestOptions: queryOptions))
        {
            while (iterator.HasMoreResults)
            {
                var response = await iterator.ReadNextAsync();               
                foreach (var document in response)
                {
                    Console.WriteLine($"Found document: Id={document.Id}, City={document.City}, PartitionKey={document.PartitionKey}");
                    count++;
                }
            }
        }
        
        Console.WriteLine($"Found {count} document(s) in total");
    }

    private async Task RunChangeFeedDemoAsync(Container container)
    {
        Console.WriteLine("=== Change Feed Demo ===");
        
        // Create some test documents for change feed
        Console.WriteLine("Creating additional test documents for change feed...");
        await CreateMultipleTestDocumentsAsync(container, 5);
        
        Console.WriteLine("\nTesting Change Feed - Latest Versions Mode from Beginning...");
        await TestChangeFeedLatestVersionsModeAsync(container);
        
        Console.WriteLine("\nModifying documents and testing incremental change feed...");
        await ModifyDocumentsAndTestIncrementalChangeFeedAsync(container);
    }

    private async Task CreateMultipleTestDocumentsAsync(Container container, int documentCount)
    {
        Console.WriteLine($"Creating {documentCount} test documents...");
        
        for (int i = 0; i < documentCount; i++)
        {
            string id = $"changefeed-doc-{i}";
            string partitionKey = $"pk-{i % 2}"; // Distribute across 2 partition keys
            string queryField = $"field-{i}";
            string city = $"City-{i}";
            
            await CreateDocumentAsync(container, id, queryField, partitionKey, city);
        }
        
        Console.WriteLine($"Created {documentCount} test documents successfully");
    }

    private async Task TestChangeFeedLatestVersionsModeAsync(Container container)
    {
        Console.WriteLine("Testing Change Feed Latest Versions Mode from Beginning...");
        
        string continuationToken = null;
        int pageHintSize = 2;
        
        using FeedIterator<TestDocument> feedIterator = container.GetChangeFeedIterator<TestDocument>(
            ChangeFeedStartFrom.Beginning(),
            ChangeFeedMode.LatestVersion,
            new ChangeFeedRequestOptions { PageSizeHint = pageHintSize });

        int maxDocCountReturnedPerRequest = 0;
        List<TestDocument> changedDocuments = new List<TestDocument>();
        int pageCount = 0;
        
        while (feedIterator.HasMoreResults)
        {
            FeedResponse<TestDocument> response = await feedIterator.ReadNextAsync();
            pageCount++;
            
            Console.WriteLine($"Page {pageCount}: Status Code = {response.StatusCode}");
            
            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                Console.WriteLine("No more changes available - received NotModified status");
                break;
            }
            else
            {
                int docCount = 0;
                foreach (var item in response)
                {
                    changedDocuments.Add(item);
                    Console.WriteLine($"  Changed document: Id={item.Id}, City={item.City}, PartitionKey={item.PartitionKey}");
                    docCount++;
                }
                maxDocCountReturnedPerRequest = Math.Max(maxDocCountReturnedPerRequest, docCount);
                Console.WriteLine($"  Documents in this page: {docCount}");
            }
            continuationToken = response.ContinuationToken;
        }

        Console.WriteLine($"Change Feed Summary:");
        Console.WriteLine($"  Total documents retrieved: {changedDocuments.Count}");
        Console.WriteLine($"  Max documents per request: {maxDocCountReturnedPerRequest}");
        Console.WriteLine($"  Total pages processed: {pageCount}");
        Console.WriteLine($"  Final continuation token: {continuationToken?.Substring(0, Math.Min(50, continuationToken.Length))}...");
    }

    private async Task ModifyDocumentsAndTestIncrementalChangeFeedAsync(Container container)
    {
        Console.WriteLine("Setting up change feed iterator from Now...");
        
        // Create iterator starting from Now to catch only new changes
        using FeedIterator<TestDocument> feedIterator = container.GetChangeFeedIterator<TestDocument>(
            ChangeFeedStartFrom.Now(),
            ChangeFeedMode.LatestVersion,
            new ChangeFeedRequestOptions { PageSizeHint = 5 });

        // First, drain any existing changes (should be empty since we're starting from Now)
        Console.WriteLine("Draining existing changes (should be none)...");
        await DrainChangeFeedAsync(feedIterator, "Initial drain");

        // Now modify some documents
        Console.WriteLine("\nModifying existing documents...");
        await UpdateDocumentAndVerifyAsync(container, "changefeed-doc-0", "pk-0", "Modified-City-0");
        await UpdateDocumentAndVerifyAsync(container, "changefeed-doc-1", "pk-1", "Modified-City-1");
        
        // Create a new document
        await CreateDocumentAsync(container, "new-doc-after-changefeed", "new-field", "pk-0", "New-City");
        
        // Now check the change feed for these modifications
        Console.WriteLine("\nChecking change feed for recent modifications...");
        List<TestDocument> recentChanges = await DrainChangeFeedAsync(feedIterator, "After modifications");
        
        Console.WriteLine($"Found {recentChanges.Count} recent changes");
        foreach (var doc in recentChanges)
        {
            Console.WriteLine($"  Recent change: Id={doc.Id}, City={doc.City}, PartitionKey={doc.PartitionKey}");
        }
    }

    private async Task<List<TestDocument>> DrainChangeFeedAsync(FeedIterator<TestDocument> feedIterator, string context)
    {
        List<TestDocument> allChanges = new List<TestDocument>();
        int pageCount = 0;
        
        Console.WriteLine($"Draining change feed ({context})...");
        
        while (feedIterator.HasMoreResults)
        {
            FeedResponse<TestDocument> response = await feedIterator.ReadNextAsync();
            pageCount++;
            
            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                Console.WriteLine($"  Page {pageCount}: No more changes (NotModified)");
                break;
            }
            else
            {
                int docCount = 0;
                foreach (var item in response)
                {
                    allChanges.Add(item);
                    docCount++;
                }
                Console.WriteLine($"  Page {pageCount}: Found {docCount} changes");
            }
        }
        
        Console.WriteLine($"Completed draining change feed - Total: {allChanges.Count} documents, {pageCount} pages");
        return allChanges;
    }

    private async Task RunPatchOperationsDemoAsync(Container container)
    {
        Console.WriteLine("=== Patch Operations Demo ===");
        
        // Create a document with initial data for patch operations
        string documentId = Guid.NewGuid().ToString();
        string partitionKey = "patch-test";
        string queryField = "patch-field";
        
        Console.WriteLine("Creating initial document for patch operations...");
        
        // Create a more complex document structure for patch testing
        dynamic initialDocument = new
        {
            id = documentId,
            name = "John Doe",
            age = 30,
            score = 100,
            hobbies = new[] { "reading", "swimming" },
            address = new { city = "Seattle", state = "WA" },
            inventory = new { quantity = 50, price = 25.99 },
            stats = new { views = 1000, likes = 75 },
            pk = partitionKey,
            queryfield = queryField
        };
        
        // Create hierarchical partition key
        PartitionKey hierarchicalPK = new PartitionKeyBuilder()
            .Add(partitionKey)
            .Add(queryField)
            .Build();
        
        // Create the document
        var createResponse = await container.CreateItemAsync(initialDocument, hierarchicalPK);
        Console.WriteLine($"Created initial document - Status: {createResponse.StatusCode}");
        
        // Read and display the initial document
        var readResponse = await container.ReadItemAsync<dynamic>(documentId, hierarchicalPK);
        Console.WriteLine($"Initial document: {JsonConvert.SerializeObject(readResponse.Resource, Formatting.Indented)}");
        
        // 1. Test PATCH: Replace operation
        Console.WriteLine("\n1. Testing PATCH Replace operation (name: John Doe -> Jane Doe)...");
        var replaceOperations = new[]
        {
            PatchOperation.Replace("/name", "Jane Doe")
        };
        
        ItemResponse<dynamic> replaceResponse = await container.PatchItemAsync<dynamic>(
            id: documentId,
            partitionKey: hierarchicalPK,
            patchOperations: replaceOperations);
        
        Console.WriteLine($"Replace operation - Status: {replaceResponse.StatusCode}");
        Console.WriteLine($"Updated document: {JsonConvert.SerializeObject(replaceResponse.Resource, Formatting.Indented)}");
        
        // 2. Test PATCH: Add operation
        Console.WriteLine("\n2. Testing PATCH Add operation (adding email field)...");
        var addOperations = new[]
        {
            PatchOperation.Add("/email", "jane.doe@example.com")
        };
        
        ItemResponse<dynamic> addResponse = await container.PatchItemAsync<dynamic>(
            id: documentId,
            partitionKey: hierarchicalPK,
            patchOperations: addOperations);
        
        Console.WriteLine($"Add operation - Status: {addResponse.StatusCode}");
        Console.WriteLine($"Updated document: {JsonConvert.SerializeObject(addResponse.Resource, Formatting.Indented)}");
        
        // 3. Test PATCH: Remove operation
        Console.WriteLine("\n3. Testing PATCH Remove operation (removing age field)...");
        var removeOperations = new[]
        {
            PatchOperation.Remove("/age")
        };
        
        ItemResponse<dynamic> removeResponse = await container.PatchItemAsync<dynamic>(
            id: documentId,
            partitionKey: hierarchicalPK,
            patchOperations: removeOperations);
        
        Console.WriteLine($"Remove operation - Status: {removeResponse.StatusCode}");
        Console.WriteLine($"Updated document: {JsonConvert.SerializeObject(removeResponse.Resource, Formatting.Indented)}");
        
        // 4. Test PATCH: Array operations (add to array)
        Console.WriteLine("\n4. Testing PATCH Array operations (adding 'hiking' to hobbies)...");
        var arrayOperations = new[]
        {
            PatchOperation.Add("/hobbies/-", "hiking")
        };
        
        ItemResponse<dynamic> arrayResponse = await container.PatchItemAsync<dynamic>(
            id: documentId,
            partitionKey: hierarchicalPK,
            patchOperations: arrayOperations);
        
        Console.WriteLine($"Array add operation - Status: {arrayResponse.StatusCode}");
        Console.WriteLine($"Updated document: {JsonConvert.SerializeObject(arrayResponse.Resource, Formatting.Indented)}");
        
        // 5. Test PATCH: Nested object operations
        Console.WriteLine("\n5. Testing PATCH Nested object operations (adding zipcode to address)...");
        var nestedOperations = new[]
        {
            PatchOperation.Add("/address/zipcode", "98101")
        };
        
        ItemResponse<dynamic> nestedResponse = await container.PatchItemAsync<dynamic>(
            id: documentId,
            partitionKey: hierarchicalPK,
            patchOperations: nestedOperations);
        
        Console.WriteLine($"Nested object operation - Status: {nestedResponse.StatusCode}");
        Console.WriteLine($"Updated document: {JsonConvert.SerializeObject(nestedResponse.Resource, Formatting.Indented)}");
        
        // 6. Test PATCH: Multiple operations in a single request
        Console.WriteLine("\n6. Testing PATCH Multiple operations (replace city + remove first hobby)...");
        var multiOperations = new[]
        {
            PatchOperation.Replace("/address/city", "Redmond"),
            PatchOperation.Remove("/hobbies/0")
        };
        
        ItemResponse<dynamic> multiResponse = await container.PatchItemAsync<dynamic>(
            id: documentId,
            partitionKey: hierarchicalPK,
            patchOperations: multiOperations);
        
        Console.WriteLine($"Multiple operations - Status: {multiResponse.StatusCode}");
        Console.WriteLine($"Final document: {JsonConvert.SerializeObject(multiResponse.Resource, Formatting.Indented)}");
        
        // 7. Test PATCH: Conditional patch with filter predicate
        Console.WriteLine("\n7. Testing PATCH with conditional filter (only if name is 'Jane Doe')...");
        var conditionalOperations = new[]
        {
            PatchOperation.Add("/status", "verified")
        };
        
        var patchOptions = new PatchItemRequestOptions
        {
            FilterPredicate = "FROM c WHERE c.name = 'Jane Doe'"
        };
        
        try
        {
            ItemResponse<dynamic> conditionalResponse = await container.PatchItemAsync<dynamic>(
                id: documentId,
                partitionKey: hierarchicalPK,
                patchOperations: conditionalOperations,
                requestOptions: patchOptions);
            
            Console.WriteLine($"Conditional patch operation - Status: {conditionalResponse.StatusCode}");
            Console.WriteLine($"Document after conditional patch: {JsonConvert.SerializeObject(conditionalResponse.Resource, Formatting.Indented)}");
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.PreconditionFailed)
        {
            Console.WriteLine("Conditional patch failed - predicate condition not met");
        }
        
        // Verify current document state before Test 8
        Console.WriteLine("\nVerifying current document name before Test 8...");
        var currentDoc = await container.ReadItemAsync<dynamic>(documentId, hierarchicalPK);
        Console.WriteLine($"Current document name: '{currentDoc.Resource.name}'");
        
        // 8. Test PATCH: Conditional patch that should NOT modify the document
        Console.WriteLine("\n8. Testing PATCH with failing conditional filter (name = 'Wrong Name')...");
        Console.WriteLine("Expected behavior: Should return 200 OK but NO changes should be made");
        
        // Read current document state before patch
        var beforePatch = await container.ReadItemAsync<dynamic>(documentId, hierarchicalPK);
        string nameBefore = beforePatch.Resource.name;
        bool hadFieldBefore = beforePatch.Resource.shouldNotBeAdded != null;
        
        var failingConditionOperations = new[]
        {
            PatchOperation.Add("/shouldNotBeAdded", "this should fail")
        };
        
        var failingPatchOptions = new PatchItemRequestOptions
        {
            FilterPredicate = "FROM c WHERE c.name = 'Wrong Name'"
        };
        
        ItemResponse<dynamic> failingResponse = await container.PatchItemAsync<dynamic>(
            id: documentId,
            partitionKey: hierarchicalPK,
            patchOperations: failingConditionOperations,
            requestOptions: failingPatchOptions);
        
        Console.WriteLine($"Conditional patch completed - Status: {failingResponse.StatusCode}");
        
        // Check if the condition actually applied changes
        bool hasNewField = failingResponse.Resource.shouldNotBeAdded != null;
        string nameAfter = failingResponse.Resource.name;
        
        if (!hasNewField && nameAfter == nameBefore && !hadFieldBefore)
        {
            Console.WriteLine("CORRECT: Condition was false, no changes were made to the document");
        }
        else
        {
            Console.WriteLine("ISSUE: Condition should have been false, but changes were made!");
            Console.WriteLine($"Field 'shouldNotBeAdded' exists: {hasNewField}");
        }
        
        // 9. Test PATCH: Increment operations
        Console.WriteLine("\n9. Testing PATCH Increment operations: Incrementing inventory quantity by 10");
        var incrQuantityOperations = new[]
        {
            PatchOperation.Increment("/score", 10)
        };
        
        ItemResponse<dynamic> incrQuantityResponse = await container.PatchItemAsync<dynamic>(
            id: documentId,
            partitionKey: hierarchicalPK,
            patchOperations: incrQuantityOperations);
        
        Console.WriteLine($"Increment quantity operation - Status: {incrQuantityResponse.StatusCode}");
        Console.WriteLine($"Updated document: {JsonConvert.SerializeObject(incrQuantityResponse.Resource, Formatting.Indented)}");
        
        Console.WriteLine("\nPatch Operations Demo completed successfully!");
    }
}